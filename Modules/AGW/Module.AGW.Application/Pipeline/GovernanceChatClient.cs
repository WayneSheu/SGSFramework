using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Services;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Pipeline;

/// <summary>Token 治理：呼叫前檢查並預留額度，結束後以實際用量結算並留下用量紀錄。位於快取之後，命中快取不扣額度。</summary>
public sealed class GovernanceChatClient(IChatClient inner, BudgetLedger ledger, IUsageRecorder recorder,
    IOptionsMonitor<AiGatewayOptions> core, TimeProvider time) : DelegatingChatClient(inner)
{
    private static readonly Meter Meter = new(AiTelemetry.SourceName);
    private static readonly Counter<long> Tokens = Meter.CreateCounter<long>("ai.gateway.tokens", description: "AI Token 用量");

    private sealed record Usage(long Input, long Output, bool Estimated);

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var call = Begin(list, options);
        try
        {
            var response = await base.GetResponseAsync(list, options, cancellationToken).ConfigureAwait(false);
            Complete(call, options, UsageOutcome.Succeeded, Measure(response.Usage, call.Input, response.Text), response.ModelId);
            return response;
        }
        catch (Exception ex)
        {
            Fail(call, options, ex);
            throw;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var call = Begin(list, options);
        var usage = new UsageDetails();
        var hasUsage = false;
        var outputEstimate = 0L;
        string? model = null;
        // 使用者中途離開（未列舉完）也會執行 finally，因此預設為取消
        var outcome = UsageOutcome.Canceled;
        try
        {
            var stream = base.GetStreamingResponseAsync(list, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            await using (stream.ConfigureAwait(false))
            {
                while (true)
                {
                    try
                    {
                        if (!await stream.MoveNextAsync().ConfigureAwait(false)) break;
                    }
                    catch (Exception ex)
                    {
                        outcome = OutcomeOf(ex);
                        throw;
                    }
                    var update = stream.Current;
                    model ??= update.ModelId;
                    foreach (var u in update.Contents.OfType<UsageContent>()) { usage.Add(u.Details); hasUsage = true; }
                    outputEstimate += AiTokenEstimator.Estimate(update.Text);
                    yield return update;
                }
            }
            outcome = UsageOutcome.Succeeded;
        }
        finally
        {
            var measured = hasUsage && usage.InputTokenCount is not null
                ? new Usage(usage.InputTokenCount ?? 0, usage.OutputTokenCount ?? 0, false)
                : outcome is UsageOutcome.Succeeded or UsageOutcome.Canceled || outputEstimate > 0
                    ? new Usage(call.Input, outputEstimate, true)
                    : new Usage(0, 0, false);
            Complete(call, options, outcome, measured, model);
        }
    }

    private sealed record Call(BudgetLedger.Reservation Reservation, long Input, long StartedAt);

    private Call Begin(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        var input = AiTokenEstimator.Estimate(messages);
        var output = options?.MaxOutputTokens ?? core.CurrentValue.MaxOutputTokens;
        var started = time.GetTimestamp();
        try
        {
            return new Call(ledger.Reserve(options.GetAiContext(), input + output), input, started);
        }
        catch (AiQuotaExceededException)
        {
            Record(options, UsageOutcome.QuotaExceeded, new Usage(0, 0, false), 0, null, started);
            throw;
        }
    }

    private void Fail(Call call, ChatOptions? options, Exception ex)
    {
        var outcome = OutcomeOf(ex);
        // 取消時模型通常已在運算但不會回報用量，以輸入估算值計入
        Complete(call, options, outcome, outcome == UsageOutcome.Canceled ? new Usage(call.Input, 0, true) : new Usage(0, 0, false), null);
    }

    private static UsageOutcome OutcomeOf(Exception ex) => ex switch
    {
        OperationCanceledException => UsageOutcome.Canceled,
        AiPromptRejectedException => UsageOutcome.Rejected,
        _ => UsageOutcome.Failed
    };

    private void Complete(Call call, ChatOptions? options, UsageOutcome outcome, Usage usage, string? model)
    {
        var state = AgwCallState.From(options);
        var cost = state?.CostOf?.Invoke(usage.Input, usage.Output) ?? 0m;
        ledger.Settle(call.Reservation, usage.Input + usage.Output, cost, state?.IsCloud ?? false);
        Record(options, outcome, usage, cost, model, call.StartedAt);
    }

    private void Record(ChatOptions? options, UsageOutcome outcome, Usage usage, decimal cost, string? model, long startedAt)
    {
        var context = options.GetAiContext();
        var state = AgwCallState.From(options);
        var duration = time.GetElapsedTime(startedAt);
        recorder.Record(UsageRecordFactory.Create(context, state, outcome, time.GetUtcNow(), duration, usage.Input, usage.Output, usage.Estimated, cost, model));
        if (usage.Input + usage.Output > 0)
        {
            Tokens.Add(usage.Input + usage.Output,
                new KeyValuePair<string, object?>("ai.module", context.Module),
                new KeyValuePair<string, object?>("ai.target", state?.Target ?? "none"));
        }
    }

    private static Usage Measure(UsageDetails? usage, long inputEstimate, string? text) =>
        usage is { InputTokenCount: { } i, OutputTokenCount: { } o }
            ? new Usage(i, o, false)
            : new Usage(inputEstimate, AiTokenEstimator.Estimate(text), true);
}

public static class UsageRecordFactory
{
    public static AiUsageRecord Create(AiRequestContext context, AgwCallState? state, UsageOutcome outcome, DateTimeOffset now, TimeSpan duration,
        long input = 0, long output = 0, bool estimated = false, decimal cost = 0, string? model = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new AiUsageRecord
        {
            OccurredAtUtc = now,
            Module = Clip(context.Module, 32) ?? "unknown",
            Workload = Clip(context.Workload, 64) ?? "unknown",
            LabId = Clip(context.LabId, 64),
            ProjectId = Clip(context.ProjectId, 64),
            UserId = Clip(context.UserId, 64),
            Target = Clip(state?.Target, 64),
            Model = Clip(model ?? state?.Model, 128),
            IsCloud = state?.IsCloud ?? false,
            RouteReason = Clip(state?.RouteReason, 64),
            InputTokens = input,
            OutputTokens = output,
            IsEstimated = estimated,
            Cost = cost,
            Outcome = outcome,
            DurationMs = (int)Math.Min(int.MaxValue, duration.TotalMilliseconds),
            TraceId = Clip(context.TraceId, 64)
        };
    }

    private static string? Clip(string? value, int max) => value is { Length: var n } && n > max ? value[..max] : value;
}
