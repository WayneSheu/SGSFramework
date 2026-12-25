using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>
/// 計時等待節點續行（由 SLA 巡檢呼叫）：到期的流程在單一交易內鎖定、驗證仍停在該等待節點後，自節點的下一個節點續行。
/// 冪等：流程已結案、已離開節點或尚未到期時不做任何事；單筆失敗不影響其他筆。
/// </summary>
public sealed class WorkflowWaitService(
    WFLDbContext db,
    WorkflowRuntime runtime,
    WflNotifier notifier,
    IOptions<WflOptions> options,
    TimeProvider clock,
    ILogger<WorkflowWaitService> logger)
{
    /// <returns>(成功續行筆數, 失敗筆數)</returns>
    public async Task<(int Resumed, int Failed)> ResumeDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var batch = Math.Clamp(options.Value.SlaPatrolBatchSize, 1, 1000);
        var ids = await db.Processes.AsNoTracking()
            .Where(p => p.Status == ProcessStatus.Running && p.WaitUntilUtc != null && p.WaitUntilUtc <= now)
            .OrderBy(p => p.WaitUntilUtc).Select(p => p.Id).Take(batch).ToListAsync(ct).ConfigureAwait(false);

        int resumed = 0, failed = 0;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var pending = new PendingNotifications();
            try
            {
                var ok = await WflTransaction.RunAsync(db, token => ResumeCoreAsync(id, pending, token), ct).ConfigureAwait(false);
                if (ok == true) { resumed++; await notifier.FlushAsync(pending, ct).ConfigureAwait(false); }
                else if (ok is null) failed++;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                failed++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                db.ChangeTracker.Clear();
                failed++;
                logger.LogError(ex, "[WFL] 流程 {ProcessId} 等待節點續行失敗。", id);
            }
        }

        return (resumed, failed);
    }

    /// <returns>true＝已續行；false＝不需處理；null＝失敗</returns>
    private async Task<bool?> ResumeCoreAsync(Guid processId, PendingNotifications pending, CancellationToken ct)
    {
        var process = await WorkflowLauncher.LockProcessAsync(db, processId, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (process is null || process.Status != ProcessStatus.Running || process.WaitUntilUtc is not { } until || until > now) return false;

        var model = await runtime.LoadModelAsync(process.DefinitionId, ct).ConfigureAwait(false);
        var node = model?.Find(process.CurrentNodeId);
        if (model is null || node is null || node.Type != NodeType.Wait)
        {
            logger.LogError("[WFL] 流程 {ProcessId} 找不到等待節點，無法續行。", processId);
            return null;
        }

        process.WaitUntilUtc = null;
        runtime.AddTimeline(process.Id, TimelineEvents.WaitDone, node, null, null, "等待期滿，繼續後續流程", now);
        var nav = WorkflowNavigator.Walk(model, node.Next, WorkflowRuntime.ParseVariables(process.VariablesJson));
        var error = await runtime.EnterAsync(process, nav, pending, ct, model).ConfigureAwait(false);
        if (error is not null)
        {
            db.ChangeTracker.Clear();
            logger.LogError("[WFL] 流程 {ProcessId} 等待期滿後續行失敗：{Error}", processId, error);
            return null;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }
}
