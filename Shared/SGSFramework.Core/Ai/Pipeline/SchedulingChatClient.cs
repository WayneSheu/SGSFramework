using System.ClientModel;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.AI;

namespace SGSFramework.Core.Ai.Pipeline;

/// <summary>
/// 地端算力排程層：呼叫模型前向 <see cref="IAiTaskScheduler"/> 取得租約，完成（串流則為列舉結束）後歸還。
/// 位於韌性層外側：排隊時間不計入模型逾時，重試期間保留算力。租約指定節點時改用該節點的端點；
/// 節點連不上且尚未輸出任何內容時，歸還後改向其他節點取得租約（健康檢查判定停機前的空窗）。
/// </summary>
public sealed class SchedulingChatClient(IChatClient inner, IAiTaskScheduler scheduler) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var failed = new List<string>();
        Exception? failure = null;
        while (true)
        {
            await using var lease = await AcquireAsync(list, options, failed, failure, cancellationToken).ConfigureAwait(false);
            try
            {
                return await base.GetResponseAsync(list, Apply(options, lease), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (CanSwitchNode(ex, lease, cancellationToken))
            {
                failure = ex;
                failed.Add(lease.NodeName);
                RecordSwitch(options, lease, ex);
            }
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var failed = new List<string>();
        Exception? failure = null;
        while (true)
        {
            await using var lease = await AcquireAsync(list, options, failed, failure, cancellationToken).ConfigureAwait(false);
            await using var updates = base.GetStreamingResponseAsync(list, Apply(options, lease), cancellationToken).GetAsyncEnumerator(cancellationToken);
            bool any;
            try
            {
                any = await updates.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (CanSwitchNode(ex, lease, cancellationToken))
            {
                failure = ex;
                failed.Add(lease.NodeName);
                RecordSwitch(options, lease, ex);
                continue;
            }

            // 首段輸出後不再切換節點，避免內容重複
            for (; any; any = await updates.MoveNextAsync().ConfigureAwait(false)) yield return updates.Current;
            yield break;
        }
    }

    private static void RecordSwitch(ChatOptions? options, IAiComputeLease lease, Exception ex) =>
        options.GetAiTrace()?.Add(AiStepKind.NodeSwitch, lease.NodeName, AiStepStatus.Failed, error: AiErrorRules.Classify(ex));

    /// <summary>節點本身連不上才換；逾時不換（可能已執行很久），請求錯誤換了也一樣。</summary>
    private static bool CanSwitchNode(Exception ex, IAiComputeLease lease, CancellationToken cancellationToken) =>
        lease.Endpoint is not null && !cancellationToken.IsCancellationRequested && ex switch
        {
            ClientResultException e => e.Status is 0 or 502 or 503,
            HttpRequestException e => e.StatusCode is null or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable,
            _ => false
        };

    private async ValueTask<IAiComputeLease> AcquireAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options, List<string> failed, Exception? failure,
        CancellationToken cancellationToken)
    {
        var context = options.GetAiContext();
        var tokens = AiTokenEstimator.Estimate(messages) + (options?.MaxOutputTokens ?? 0);
        var request = new AiComputeRequest(context.Priority, context.Tier, tokens, context.MaxQueueWait) { ExcludedNodes = failed, Module = context.Module, Workload = context.Workload };
        var trace = options.GetAiTrace();
        var started = trace?.Start();
        if (await scheduler.AcquireAsync(request, cancellationToken).ConfigureAwait(false) is { } lease)
        {
            trace?.Add(AiStepKind.Queue, lease.NodeName, AiStepStatus.Ok, started);
            return lease;
        }
        trace?.Add(AiStepKind.Queue, "none", AiStepStatus.Failed, started, error: AiErrorKind.Capacity);
        // 沒有其他節點可換：保留原本的錯誤，讓路由層依錯誤類型備援
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
        throw new AiCapacityException("AI 算力忙碌中，請稍後再試。");
    }

    private static ChatOptions? Apply(ChatOptions? options, IAiComputeLease lease) =>
        lease.Endpoint is { } endpoint ? options.WithAiEndpoint(endpoint) : options;
}
