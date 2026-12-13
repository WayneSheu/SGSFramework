using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// 子流程結案後續行父流程（由 Outbox 投遞「子流程結案事件」時呼叫）。
/// 在獨立交易內鎖定父流程，確認它仍停在該 SubProcess 節點且此子單是該節點最新的子單後，
/// 依子單結果寫入結果變數並走 OnApproved／OnRejected。冪等：重複投遞、父流程已前進或已結案時不做任何事。
/// 鎖順序固定為「先子後父」：本服務只鎖父流程（子流程此時已結案），不會與子流程的簽核交易互鎖。
/// </summary>
public sealed class WorkflowSubProcessService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    WflNotifier notifier,
    TimeProvider clock,
    ILogger<WorkflowSubProcessService> logger)
{
    /// <returns>null＝成功或不需處理；否則為錯誤訊息（呼叫端應重試）</returns>
    public async Task<string?> ResumeParentAsync(Guid childProcessId, CancellationToken ct)
    {
        var child = await db.Processes.AsNoTracking().Where(p => p.Id == childProcessId)
            .Select(p => new { p.Status, p.ParentProcessId, p.ParentNodeId, p.CreatedAtUtc, p.DefinitionKey }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (child is null) return null;
        if (child.Status == ProcessStatus.Running || child.ParentProcessId is not { } parentId || child.ParentNodeId is not { } nodeId) return null;

        var pending = new PendingNotifications();
        string? error;
        try
        {
            error = await WflTransaction.RunAsync(db, token => ResumeCoreAsync(childProcessId, parentId, nodeId, child.Status, child.DefinitionKey, pending, token), ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return "父流程同時被其他操作修改，稍後重試。";
        }

        if (error is null) await notifier.FlushAsync(pending, ct).ConfigureAwait(false);
        return error;
    }

    private async Task<string?> ResumeCoreAsync(Guid childId, Guid parentId, string nodeId, ProcessStatus childStatus, string childKey, PendingNotifications pending, CancellationToken ct)
    {
        var parent = await WorkflowLauncher.LockProcessAsync(db, parentId, ct).ConfigureAwait(false);
        if (parent is null || parent.Status != ProcessStatus.Running || !string.Equals(parent.CurrentNodeId, nodeId, StringComparison.Ordinal)) return null;

        // 只接受該節點「最新」的子單（節點被重新進入時，舊子單的延遲事件不得續行）
        var latest = await db.Processes.AsNoTracking()
            .Where(p => p.ParentProcessId == parentId && p.ParentNodeId == nodeId)
            .OrderByDescending(p => p.CreatedAtUtc).Select(p => p.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (latest != childId) return null;

        var model = await runtime.LoadModelAsync(parent.DefinitionId, ct).ConfigureAwait(false);
        var node = model?.Find(nodeId);
        if (model is null || node is null || node.Type != NodeType.SubProcess)
        {
            logger.LogError("[WFL] 父流程 {ProcessId} 找不到子流程節點 {NodeId}，無法續行。", parentId, nodeId);
            db.ChangeTracker.Clear();
            return $"父流程找不到子流程節點「{nodeId}」。";
        }

        var result = childStatus switch { ProcessStatus.Approved => "Approved", ProcessStatus.Rejected => "Rejected", _ => "Withdrawn" };
        var variables = WorkflowRuntime.ParseVariables(parent.VariablesJson);
        if (!string.IsNullOrEmpty(node.SubOutputVariable))
        {
            var merged = variables is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
            merged[node.SubOutputVariable] = result;
            parent.VariablesJson = merged.ToJsonString();
            variables = merged;
        }

        runtime.AddTimeline(parent.Id, TimelineEvents.SubDone, node, null, null, $"子流程 {childKey} 結案：{WorkflowRuntime.OutcomeName(childStatus)}", clock.GetUtcNow());

        NavigationResult nav;
        if (childStatus == ProcessStatus.Approved) nav = WorkflowNavigator.Walk(model, node.OnApproved, variables);
        else nav = node.OnRejected is null ? NavigationResult.End(ProcessStatus.Rejected) : WorkflowNavigator.Walk(model, node.OnRejected, variables);

        var error = await runtime.EnterAsync(parent, nav, pending, ct, model).ConfigureAwait(false);
        if (error is not null)
        {
            db.ChangeTracker.Clear();
            logger.LogError("[WFL] 父流程 {ProcessId} 子流程結案後續行失敗：{Error}", parentId, error);
            return error;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return null;
    }
}
