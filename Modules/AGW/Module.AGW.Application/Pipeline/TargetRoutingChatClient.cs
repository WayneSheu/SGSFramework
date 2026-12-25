using System.ClientModel;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Routing;
using SGS.Modules.AGW.Application.Services;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Ai.Pipeline;

namespace SGS.Modules.AGW.Application.Pipeline;

/// <summary>
/// 路由與備援（管線末端）：篩出可用目標 → 策略排序 → 依序嘗試，暫時性錯誤、斷路或算力不足時換下一個。
/// 每個目標各有「算力排程（僅地端）→ 韌性 → 推理控制 → Keyed 上游」與斷路器。
/// 串流只在收到第一段輸出前可以切換，之後的錯誤直接拋出（已輸出的內容無法收回）。
/// </summary>
public sealed class TargetRoutingChatClient : IChatClient
{
    private static readonly Meter Meter = new(AiTelemetry.SourceName);
    private static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>("ai.gateway.fallbacks", description: "切換到備援目標次數");
    private static readonly Counter<long> Bursts = Meter.CreateCounter<long>("ai.gateway.bursts", description: "依算力建議溢出到雲端次數");

    private readonly IChatClient _upstream;
    private readonly TargetCatalog _catalog;
    private readonly IAiTaskScheduler _scheduler;
    private readonly IAiPlacementAdvisor _advisor;
    private readonly IServiceProvider _strategies;
    private readonly ICloudSpendGate _cloudSpend;
    private readonly IOptionsMonitor<AiGatewayOptions> _core;
    private readonly IOptionsMonitor<AgwOptions> _agw;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<TargetRoutingChatClient> _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<AgwTarget, Route> _routes = new();

    public TargetRoutingChatClient(
        [FromKeyedServices(AiServiceKeys.UpstreamRawChatClient)] IChatClient upstream,
        TargetCatalog catalog, IAiTaskScheduler scheduler, IAiPlacementAdvisor advisor, IServiceProvider strategies, ICloudSpendGate cloudSpend,
        IOptionsMonitor<AiGatewayOptions> core, IOptionsMonitor<AgwOptions> agw, ILoggerFactory loggerFactory, TimeProvider time)
    {
        (_upstream, _catalog, _scheduler, _advisor, _strategies, _cloudSpend) = (upstream, catalog, scheduler, advisor, strategies, cloudSpend);
        (_core, _agw, _loggerFactory, _time) = (core, agw, loggerFactory, time);
        _logger = loggerFactory.CreateLogger<TargetRoutingChatClient>();
    }

    private sealed record Route(IChatClient Client, ResiliencePipeline Breaker, CircuitBreakerStateProvider State);

    private sealed record Attempt(AgwTarget Target, TimeSpan? MaxWait);

    /// <summary>目標的斷路狀態（管理頁顯示用）。</summary>
    public string GetCircuitState(AgwTarget target) =>
        _routes.TryGetValue(target, out var r) ? r.State.CircuitState.ToString() : nameof(CircuitState.Closed);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        Exception? last = null;
        var attempts = Plan(list, options);
        for (var i = 0; i < attempts.Count; i++)
        {
            var (target, attemptOptions) = Prepare(attempts[i], options, i);
            var route = GetRoute(target);
            try
            {
                return await route.Breaker.ExecuteAsync(
                    static async (s, ct) => await s.Client.GetResponseAsync(s.List, s.Options, ct).ConfigureAwait(false),
                    (route.Client, List: list, Options: attemptOptions), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (CanFallback(ex) && !cancellationToken.IsCancellationRequested)
            {
                last = OnFailed(target, ex, attempts, i, options);
            }
        }
        throw Exhausted(last);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        Exception? last = null;
        var attempts = Plan(list, options);
        for (var i = 0; i < attempts.Count; i++)
        {
            var (target, attemptOptions) = Prepare(attempts[i], options, i);
            var route = GetRoute(target);
            var stream = route.Client.GetStreamingResponseAsync(list, attemptOptions, cancellationToken).GetAsyncEnumerator(cancellationToken);
            await using (stream.ConfigureAwait(false))
            {
                bool hasNext;
                try
                {
                    hasNext = await route.Breaker.ExecuteAsync(static async (s, _) => await s.MoveNextAsync().ConfigureAwait(false), stream, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (CanFallback(ex) && !cancellationToken.IsCancellationRequested)
                {
                    last = OnFailed(target, ex, attempts, i, options);
                    continue;
                }

                while (hasNext)
                {
                    yield return stream.Current;
                    hasNext = await stream.MoveNextAsync().ConfigureAwait(false);
                }
                yield break;
            }
        }
        throw Exhausted(last);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() => _routes.Clear(); // 上游由 DI 容器管理

    /// <summary>可換下一個目標的錯誤；400／401／403 屬請求或設定問題，換目標也不會成功。</summary>
    public static bool CanFallback(Exception ex) =>
        ex is AiCapacityException or BrokenCircuitException
        || ResilienceChatClient.IsTransient(ex)
        || ex is ClientResultException { Status: 404 or >= 500 }
        || ex is HttpRequestException { StatusCode: { } code } && ((int)code == 404 || (int)code >= 500);

    /// <summary>是否可送往雲端：任一條件不符即排除，不以例外中斷（改由地端處理）。</summary>
    private bool IsCloudEligible(AgwTarget target, IReadOnlyList<ChatMessage> messages, AiRequestContext context, AgwCallState? state, int input, int output) =>
        _core.CurrentValue is { MaskPii: true } core
        && context.DataClass != AiDataClass.Confidential
        && state is not { GuardFlagged: true }
        && core.Cloud.IsAllowed(target.Endpoint.BaseUrl)
        && TierRules.IsTextOnly(messages)
        && _cloudSpend.CanSpend(target.Cost(input, output));

    private List<Attempt> Plan(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        if (!_core.CurrentValue.Enabled) throw new AiGatewayException("AI 模型服務未啟用（AiGateway:Enabled=false）。");
        var context = options.GetAiContext();
        var state = AgwCallState.From(options);
        var input = AiTokenEstimator.Estimate(messages);
        var output = options?.MaxOutputTokens ?? _core.CurrentValue.MaxOutputTokens;

        var eligible = _catalog.Current.Targets
            .Where(t => TierMatchRules.CanServe(t, context.Tier) && (!t.IsCloud || IsCloudEligible(t, messages, context, state, input, output)))
            .ToList();
        var advice = _advisor.Advise(new AiPlacementRequest(context.Priority, context.Tier, input + output, eligible.Any(t => t.IsCloud)));
        var strategy = _strategies.GetRequiredKeyedService<IAiRoutingStrategy>(_agw.CurrentValue.Routing.Strategy);
        var ranked = strategy.Rank(new RoutingInput(context.Tier, input, output, advice, eligible));
        if (ranked.Count == 0) throw new AiGatewayException("沒有可處理此要求的 AI 模型，請檢查閘道目標設定。");

        if (state is not null) state.RouteReason = ranked[0].IsCloud && advice.Placement == AiPlacement.Cloud ? $"burst:{advice.Reason}" : "primary";
        if (ranked[0].IsCloud && advice.Placement == AiPlacement.Cloud)
        {
            Bursts.Add(1, new KeyValuePair<string, object?>("ai.burst.reason", advice.Reason));
            _logger.LogInformation("[AGW] 工作 {Workload} 溢出到 {Target}（{Reason}）。", context.Workload, ranked[0].Name, advice.Reason);
        }

        var shortWait = TimeSpan.FromSeconds(_agw.CurrentValue.Routing.FallbackQueueWaitSeconds);
        var plan = new List<Attempt>(ranked.Count + 1);
        for (var i = 0; i < ranked.Count; i++)
        {
            var hasNext = i < ranked.Count - 1;
            var wait = hasNext && (context.MaxQueueWait is null || context.MaxQueueWait > shortWait) ? shortWait : context.MaxQueueWait;
            plan.Add(new Attempt(ranked[i], wait));
        }
        // 前面只短暫排隊的地端目標：其他目標都失敗時，回來依原本的等待條件排隊，不因短暫滿載而失敗
        if (ranked.Count > 1 && ranked.FirstOrDefault(t => t.UseCompute) is { } local && ranked[^1] != local)
            plan.Add(new Attempt(local, context.MaxQueueWait));
        return plan;
    }

    private static (AgwTarget Target, ChatOptions Options) Prepare(Attempt attempt, ChatOptions? options, int index)
    {
        var target = attempt.Target;
        if (AgwCallState.From(options) is { } state)
        {
            state.Target = target.Name;
            state.Model = target.Endpoint.Model;
            state.IsCloud = target.IsCloud;
            state.CostOf = target.Cost;
            if (index > 0) state.RouteReason = "fallback";
        }
        var context = options.GetAiContext() with { MaxQueueWait = attempt.MaxWait };
        return (target, options.WithAiContext(context).WithAiEndpoint(target.Endpoint));
    }

    private Exception OnFailed(AgwTarget target, Exception ex, List<Attempt> attempts, int index, ChatOptions? options)
    {
        if (index < attempts.Count - 1)
        {
            options.GetAiTrace()?.Add(AiStepKind.Fallback, $"{target.Name} → {attempts[index + 1].Target.Name}", AiStepStatus.Failed, error: AiErrorRules.Classify(ex));
            Fallbacks.Add(1, new KeyValuePair<string, object?>("ai.target", target.Name));
            _logger.LogWarning("[AGW] 目標 {Target} 失敗（{ExceptionType}），改用 {Next}。", target.Name, ex.GetType().Name, attempts[index + 1].Target.Name);
        }
        else
        {
            _logger.LogWarning("[AGW] 目標 {Target} 失敗（{ExceptionType}），已無其他目標。", target.Name, ex.GetType().Name);
        }
        return ex;
    }

    private static Exception Exhausted(Exception? last)
    {
        if (last is null or BrokenCircuitException) return new AiGatewayException("AI 模型服務連續失敗，暫停使用中，請稍後再試。", last);
        ExceptionDispatchInfo.Throw(last); // 保留原始例外型別與堆疊，呼叫端沿用既有的錯誤處理
        return last;
    }

    private Route GetRoute(AgwTarget target)
    {
        if (_routes.TryGetValue(target, out var existing)) return existing;
        // 組態更新後舊目標不再使用；清除以免累積（進行中的呼叫仍持有自己的參考）
        var current = _catalog.Current.Targets;
        foreach (var stale in _routes.Keys.Where(k => !current.Contains(k)).ToList()) _routes.TryRemove(stale, out _);
        return _routes.GetOrAdd(target, CreateRoute);
    }

    private Route CreateRoute(AgwTarget target)
    {
        IChatClient client = new ReasoningControlChatClient(new NonDisposingChatClient(_upstream), _core, target.DisableReasoning);
        client = new ResilienceChatClient(client, _core, _loggerFactory.CreateLogger<ResilienceChatClient>(), target.Timeouts);
        if (target.UseCompute) client = new SchedulingChatClient(client, _scheduler);

        var routing = _agw.CurrentValue.Routing;
        var state = new CircuitBreakerStateProvider();
        var breaker = new ResiliencePipelineBuilder { TimeProvider = _time }.AddCircuitBreaker(new CircuitBreakerStrategyOptions
        {
            // 算力不足不是目標故障，不計入斷路
            ShouldHandle = new PredicateBuilder().Handle<Exception>(ex => CanFallback(ex) && ex is not AiCapacityException),
            FailureRatio = 0.5,
            MinimumThroughput = routing.BreakerMinimumFailures,
            // 單次推論可達數分鐘，取樣視窗須夠長才累積得到失敗次數
            SamplingDuration = TimeSpan.FromMinutes(30),
            BreakDuration = TimeSpan.FromSeconds(routing.BreakerBreakSeconds),
            StateProvider = state
        }).Build();
        return new Route(client, breaker, state);
    }

    /// <summary>Keyed 上游為共用 Singleton，個別路由釋放時不得一併釋放。</summary>
    private sealed class NonDisposingChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        protected override void Dispose(bool disposing) { }
    }
}
