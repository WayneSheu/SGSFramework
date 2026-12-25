using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// AI 初審續行：模型回應（或降級）後，在單一交易內鎖定流程、寫入結果變數並自 AI 節點的下一個節點續行。
/// 冪等：流程已結案、已離開該節點（例如被抽單或已續行）時不做任何事。模型呼叫在本服務之外進行，不佔用交易與鎖。
/// </summary>
public sealed class WorkflowAiReviewService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    WflNotifier notifier,
    ILogger<WorkflowAiReviewService> logger)
{
    /// <summary>回傳 null 表成功（含「不需處理」）；否則為錯誤訊息（呼叫端應重試）。</summary>
    public async Task<string?> ResumeAsync(Guid processId, string nodeId, WorkflowAiReviewResult? result, string? fallbackReason, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var pending = new PendingNotifications();
        string? error;
        try
        {
            error = await WflTransaction.RunAsync(db, token => ResumeCoreAsync(processId, nodeId, result, fallbackReason, pending, token), ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return "流程同時被其他操作更新，稍後重試。";
        }

        if (error is null) await notifier.FlushAsync(pending, ct).ConfigureAwait(false);
        return error;
    }

    private async Task<string?> ResumeCoreAsync(Guid processId, string nodeId, WorkflowAiReviewResult? result, string? fallbackReason,
        PendingNotifications pending, CancellationToken ct)
    {
        var process = await WorkflowLauncher.LockProcessAsync(db, processId, ct).ConfigureAwait(false);
        if (process is null || process.Status != ProcessStatus.Running || !string.Equals(process.CurrentNodeId, nodeId, StringComparison.Ordinal))
        {
            return null;
        }

        var model = await runtime.LoadModelAsync(process.DefinitionId, ct).ConfigureAwait(false);
        var node = model?.Find(nodeId);
        if (model is null || node is null || node.Type != NodeType.AiReview) return "找不到流程定義或 AI 初審節點。";

        // 若此節點已經有進行中的簽核關卡，代表已續行過（重複投遞）
        var hasOpenStep = await db.Steps.AnyAsync(s => s.ProcessId == processId && s.Status == StepStatus.Pending, ct).ConfigureAwait(false);
        if (hasOpenStep) return null;

        runtime.MergeAiOutcome(process, node, result, fallbackReason);
        var nav = WorkflowNavigator.Walk(model, node.Next, WorkflowRuntime.ParseVariables(process.VariablesJson));
        var error = await runtime.EnterAsync(process, nav, pending, ct, model).ConfigureAwait(false);
        if (error is not null)
        {
            db.ChangeTracker.Clear();
            logger.LogError("[WFL] 流程 {ProcessId} AI 初審後續行失敗：{Error}", processId, error);
            return error;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return null;
    }
}
