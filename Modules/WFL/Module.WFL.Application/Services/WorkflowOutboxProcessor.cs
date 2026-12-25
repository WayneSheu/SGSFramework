using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>WFL 組態（appsettings 的 Wfl 區段）</summary>
public sealed class WflOptions
{
    public const string Section = "Wfl";

    /// <summary>Outbox 輪詢間隔（秒）</summary>
    public int OutboxPollSeconds { get; set; } = 5;

    /// <summary>Outbox 單批處理筆數</summary>
    public int OutboxBatchSize { get; set; } = 20;

    /// <summary>投遞失敗最大重試次數（超過即成為死信）</summary>
    public int OutboxMaxRetries { get; set; } = 10;

    /// <summary>逾期提醒次數上限（含首次提醒）</summary>
    public int MaxReminders { get; set; } = 3;

    /// <summary>SLA 巡檢單次處理的待辦上限</summary>
    public int SlaPatrolBatchSize { get; set; } = 200;

    /// <summary>工作日每日起始整點（工作小時換算用）</summary>
    public int WorkdayStartHour { get; set; } = 9;

    /// <summary>工作日每日工時</summary>
    public int WorkdayHours { get; set; } = 8;

    /// <summary>工作小時換算的時區（IANA 或 Windows 時區識別碼）</summary>
    public string TimeZoneId { get; set; } = "Asia/Taipei";
}

/// <summary>
/// Outbox 投遞：把流程結案事件交給來源模組的 <see cref="IWorkflowCompletionHandler"/>（依 BusinessModule 分派）。
/// 處理器必須冪等；失敗依指數退避重試，超過上限成為死信並保留錯誤訊息。
/// </summary>
public sealed class WorkflowOutboxDispatcher(
    WFLDbContext db,
    IEnumerable<IWorkflowCompletionHandler> handlers,
    IEnumerable<IWorkflowActionHandler> actionHandlers,
    IServiceScopeFactory scopeFactory,
    IOptions<WflOptions> options,
    TimeProvider clock,
    ILogger<WorkflowOutboxDispatcher> logger,
    IWorkflowAiReviewer? aiReviewer = null)
{
    public async Task<int> DispatchPendingAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var batch = await db.OutboxMessages
            .Where(m => m.ProcessedOnUtc == null && !m.IsDead
                        && (m.Type == WorkflowRuntime.CompletedEventType || m.Type == WorkflowRuntime.ActionEventType
                            || m.Type == WorkflowRuntime.AiReviewEventType)
                        && (m.ScheduledAtUtc == null || m.ScheduledAtUtc <= now))
            .OrderBy(m => m.OccurredOnUtc)
            .Take(Math.Clamp(options.Value.OutboxBatchSize, 1, 200))
            .ToListAsync(ct).ConfigureAwait(false);
        if (batch.Count == 0) return 0;

        foreach (var message in batch)
        {
            if (message.Type == WorkflowRuntime.ActionEventType)
            {
                await DispatchActionAsync(message, ct).ConfigureAwait(false);
                continue;
            }

            if (message.Type == WorkflowRuntime.AiReviewEventType)
            {
                await DispatchAiReviewAsync(message, ct).ConfigureAwait(false);
                continue;
            }

            try
            {
                var evt = JsonSerializer.Deserialize<WorkflowCompletedEvent>(message.Content, WorkflowModel.JsonOptions)
                    ?? throw new InvalidOperationException("Outbox 內容無法解析。");
                if (string.Equals(evt.BusinessModule, WorkflowRuntime.SubProcessModule, StringComparison.Ordinal))
                {
                    // 子流程沒有業務模組：結案事件由 WFL 自己接手，續行父流程（獨立 Scope／DbContext）
                    await ResumeParentAsync(evt.ProcessId, ct).ConfigureAwait(false);
                    message.MarkAsProcessed();
                    continue;
                }

                evt = evt with { Steps = await LoadStepOutcomesAsync(evt.ProcessId, ct).ConfigureAwait(false) };
                var targets = handlers.Where(h => string.Equals(h.BusinessModule, evt.BusinessModule, StringComparison.OrdinalIgnoreCase)).ToList();
                if (targets.Count == 0)
                {
                    logger.LogWarning("[WFL] 流程 {ProcessId} 結案事件找不到 {Module} 的處理器（模組未安裝？），略過。", evt.ProcessId, evt.BusinessModule);
                }

                foreach (var handler in targets)
                {
                    await handler.OnCompletedAsync(evt, ct).ConfigureAwait(false);
                }

                message.MarkAsProcessed();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "[WFL] 投遞 Outbox 訊息 {MessageId} 失敗（第 {Retry} 次）。", message.Id, message.RetryCount + 1);
                message.MarkAsFailed(ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message, options.Value.OutboxMaxRetries);
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return batch.Count;
    }

    private async Task ResumeParentAsync(Guid childProcessId, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkflowSubProcessService>();
        var error = await service.ResumeParentAsync(childProcessId, ct).ConfigureAwait(false);
        if (error is not null) throw new InvalidOperationException(error);
    }

    /// <summary>投遞時（交易已提交）讀取各關卡的最終結果；取消、等待中的關卡不列入</summary>
    private async Task<IReadOnlyList<WorkflowStepOutcome>> LoadStepOutcomesAsync(Guid processId, CancellationToken ct)
    {
        var steps = await db.Steps.AsNoTracking().Where(s => s.ProcessId == processId)
            .Where(s => s.Status == StepStatus.Approved || s.Status == StepStatus.Rejected || s.Status == StepStatus.Returned)
            .OrderBy(s => s.StepOrder).ToListAsync(ct).ConfigureAwait(false);
        if (steps.Count == 0) return [];

        var stepIds = steps.Select(s => s.Id).ToList();
        var tasks = await db.Tasks.AsNoTracking().Where(t => stepIds.Contains(t.StepId))
            .Where(t => t.Action == TaskAction.Approved || t.Action == TaskAction.Rejected || t.Action == TaskAction.Returned)
            .ToListAsync(ct).ConfigureAwait(false);

        var result = new List<WorkflowStepOutcome>(steps.Count);
        foreach (var step in steps)
        {
            var stepResult = step.Status switch
            {
                StepStatus.Approved => WorkflowStepResult.Approved,
                StepStatus.Rejected => WorkflowStepResult.Rejected,
                _ => WorkflowStepResult.Returned
            };
            var wanted = stepResult switch
            {
                WorkflowStepResult.Approved => TaskAction.Approved,
                WorkflowStepResult.Rejected => TaskAction.Rejected,
                _ => TaskAction.Returned
            };

            // 決定該關結果的待辦：同結果中最後完成者（會簽時為最後一位同意者；駁回為造成駁回的人）
            var decider = tasks.Where(t => t.StepId == step.Id && t.Action == wanted)
                .OrderByDescending(t => t.CompletedAtUtc).FirstOrDefault();
            result.Add(new WorkflowStepOutcome(
                step.NodeId, step.StepName, step.StepOrder, stepResult,
                decider is null ? null : decider.ActualUserId ?? decider.AssigneeUserId,
                decider is null ? null : decider.ActualName ?? decider.AssigneeName,
                decider?.Comment, decider?.CompletedAtUtc ?? step.CompletedAtUtc));
        }

        return result;
    }

    /// <summary>
    /// 執行 AI 初審：模型呼叫限時且在任何交易之外；逾時、例外、回報失敗或未安裝模型一律降級（不重試模型），
    /// 只有「續行寫入失敗」才依 Outbox 機制重試，重試用盡後再嘗試一次降級續行，確保流程不會卡在 AI 節點。
    /// </summary>
    private async Task DispatchAiReviewAsync(OutboxMessage message, CancellationToken ct)
    {
        AiReviewMessage? payload = null;
        try
        {
            payload = JsonSerializer.Deserialize<AiReviewMessage>(message.Content, WorkflowModel.JsonOptions)
                ?? throw new InvalidOperationException("Outbox 內容無法解析。");

            WorkflowAiReviewResult? result = null;
            string? fallback = null;
            if (aiReviewer is null)
            {
                fallback = "未安裝 AI 初審模型。";
            }
            else
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(payload.TimeoutSeconds));
                    result = await aiReviewer.ReviewAsync(payload.Request, cts.Token).ConfigureAwait(false);
                    if (!result.Success) fallback = result.FailureReason ?? "模型未產出可用結果。";
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    fallback = $"模型在 {payload.TimeoutSeconds} 秒內未回應。";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "[WFL] 流程 {ProcessId} AI 初審呼叫失敗，降級人工。", payload.ProcessId);
                    fallback = "AI 初審服務發生例外。";
                }
            }

            await ResumeAiAsync(payload, result is { Success: true } ? result : null, fallback, ct).ConfigureAwait(false);
            message.MarkAsProcessed();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "[WFL] 處理 AI 初審訊息 {MessageId} 失敗（第 {Retry} 次）。", message.Id, message.RetryCount + 1);
            message.MarkAsFailed(ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message, options.Value.OutboxMaxRetries);
            if (message.IsDead && payload is not null)
            {
                try
                {
                    await ResumeAiAsync(payload, null, "重試用盡，降級人工。", ct).ConfigureAwait(false);
                }
                catch (Exception inner) when (inner is not OperationCanceledException)
                {
                    logger.LogError(inner, "[WFL] 流程 {ProcessId} AI 初審降級續行仍失敗。", payload.ProcessId);
                }
            }
        }
    }

    /// <summary>以獨立 Scope（獨立 DbContext）續行，錯誤時可安全丟棄變更而不影響本批訊息的追蹤狀態</summary>
    private async Task ResumeAiAsync(AiReviewMessage payload, WorkflowAiReviewResult? result, string? fallback, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<WorkflowAiReviewService>();
        var error = await service.ResumeAsync(payload.ProcessId, payload.NodeId, result, fallback, ct).ConfigureAwait(false);
        if (error is not null) throw new InvalidOperationException(error);
    }

    /// <summary>執行 Action 節點的業務動作：失敗重試；最終失敗只在時間軸記警示，不影響流程</summary>
    private async Task DispatchActionAsync(OutboxMessage message, CancellationToken ct)
    {
        WorkflowActionContext? context = null;
        try
        {
            context = JsonSerializer.Deserialize<WorkflowActionContext>(message.Content, WorkflowModel.JsonOptions)
                ?? throw new InvalidOperationException("Outbox 內容無法解析。");
            var handler = actionHandlers.FirstOrDefault(h => string.Equals(h.ActionKey, context.ActionKey, StringComparison.OrdinalIgnoreCase));
            if (handler is null)
            {
                // 沒有處理器多半是模組尚未安裝或尚未載入：視為失敗，讓重試機制等待
                throw new InvalidOperationException($"找不到動作 {context.ActionKey} 的處理器（模組未安裝？）。");
            }

            var result = await handler.ExecuteAsync(context, ct).ConfigureAwait(false);
            if (!result.Success) throw new InvalidOperationException(result.Message ?? "業務動作回報失敗。");
            message.MarkAsProcessed();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "[WFL] 執行流程動作 {MessageId} 失敗（第 {Retry} 次）。", message.Id, message.RetryCount + 1);
            message.MarkAsFailed(ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message, options.Value.OutboxMaxRetries);
            if (message.IsDead && context is not null)
            {
                db.Timeline.Add(new WorkflowTimelineEntry
                {
                    ProcessId = context.ProcessId,
                    OccurredAtUtc = clock.GetUtcNow(),
                    EventType = TimelineEvents.Warning,
                    NodeId = context.NodeId,
                    Comment = WorkflowRuntime.Truncate($"業務動作 {context.ActionKey} 重試 {message.RetryCount} 次仍失敗：{ex.Message}", 1000)
                });
            }
        }
    }
}

/// <summary>背景輪詢 Outbox（模組卸載時隨 Host 停止）</summary>
public sealed class WorkflowOutboxWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<WflOptions> options,
    ILogger<WorkflowOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 等待 Host 與模組遷移完成
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.OutboxPollSeconds, 1, 300));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<WorkflowOutboxDispatcher>();
                var processed = await dispatcher.DispatchPendingAsync(stoppingToken).ConfigureAwait(false);
                if (processed > 0) continue; // 還有資料就立即處理下一批
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[WFL] Outbox 輪詢發生例外。");
            }

            try
            {
                await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
