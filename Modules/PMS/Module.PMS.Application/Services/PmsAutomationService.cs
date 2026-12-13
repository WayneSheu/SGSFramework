using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>協力逾期掃描結果</summary>
public sealed record CoopEscalationScanResult(int Scanned, int Started, int Skipped, int Failed, string? Note);

/// <summary>
/// 協力逾期自動升級（SDD 3.3）：掃描履約中合約的甲方協力事項，已逾期（含逾通知期限）者以合約 PM 為申請人，
/// 對流程 pms.coop.escalation 自動起單（業務模組 PMS_AUTO）。
/// 防擾民：每份合約每個台灣日曆週最多起單一次（BusinessKey 含週別，重複掃描冪等）、單次掃描最多起單 <see cref="MaxStartsPerScan"/> 筆；
/// 流程定義未發佈或工作流程模組未安裝時不做任何事；非工作日不執行。
/// </summary>
public sealed class PmsAutomationService(
    PMSDbContext db,
    HolidayService holidays,
    TimeProvider clock,
    IServiceProvider services,
    ILogger<PmsAutomationService> logger)
{
    public const string WorkflowModule = "PMS_AUTO";
    public const string DefinitionKey = "pms.coop.escalation";
    public const int MaxStartsPerScan = 50;

    private static readonly ContractStatus[] Watched = [ContractStatus.Active, ContractStatus.Accepted, ContractStatus.Warranty];

    /// <summary>業務單號：合約＋台灣 ISO 週別，同合約同週只會起單一次</summary>
    public static string BusinessKey(Guid contractId, DateOnly today) =>
        $"{contractId:N}-coop-{System.Globalization.ISOWeek.GetYear(today.ToDateTime(TimeOnly.MinValue))}W{System.Globalization.ISOWeek.GetWeekOfYear(today.ToDateTime(TimeOnly.MinValue)):00}";

    public async Task<CoopEscalationScanResult> ScanAsync(CancellationToken ct)
    {
        if (services.GetService(typeof(IWorkflowLauncher)) is not IWorkflowLauncher { IsAvailable: true } launcher)
            return new(0, 0, 0, 0, "工作流程模組未安裝，略過協力逾期掃描。");
        if (!await launcher.HasPublishedDefinitionAsync(DefinitionKey, ct).ConfigureAwait(false))
            return new(0, 0, 0, 0, $"流程 {DefinitionKey} 尚未發佈，略過協力逾期掃描。");

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.ToOffset(SlaCalculator.Offset).DateTime);
        var calendar = await holidays.LoadCalendarAsync(today.AddDays(-730), today.AddDays(730), ct).ConfigureAwait(false);
        if (!calendar.IsWorkday(today)) return new(0, 0, 0, 0, "今天不是工作日，略過協力逾期掃描。");

        var contracts = await db.Contracts.AsNoTracking().Where(c => Watched.Contains(c.Status))
            .Select(c => new { c.Id, c.ContractNo, c.Title, c.CoopNoticeWorkdays }).ToListAsync(ct).ConfigureAwait(false);

        int scanned = 0, started = 0, skipped = 0, failed = 0;
        foreach (var contract in contracts)
        {
            ct.ThrowIfCancellationRequested();
            if (started >= MaxStartsPerScan) { skipped++; continue; }

            try
            {
                var items = await db.ContractCoopItems.AsNoTracking().Include(i => i.Notices)
                    .Where(i => i.ContractId == contract.Id && !i.IsDeleted && i.Status == CoopStatus.Pending && i.DueDate < today)
                    .ToListAsync(ct).ConfigureAwait(false);
                if (items.Count == 0) continue;
                scanned++;

                var overdue = 0;
                foreach (var item in items)
                {
                    var days = ContractFulfillmentRules.EffectiveNoticeWorkdays(item.NoticeWorkdays, contract.CoopNoticeWorkdays);
                    if (ContractFulfillmentRules.State(item, item.Notices.Count > 0, today, calendar, days) is CoopState.LateNoticeOverdue or CoopState.LateNoticeDue) overdue++;
                }

                if (overdue == 0) continue;

                var pms = await db.ContractMembers.AsNoTracking()
                    .Where(m => m.ContractId == contract.Id && m.Role == ContractMemberRole.Pm).Select(m => m.UserId).ToListAsync(ct).ConfigureAwait(false);
                var projectId = await db.ContractProjects.AsNoTracking().Where(p => p.ContractId == contract.Id)
                    .Select(p => (Guid?)p.ProjectId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (pms.Count == 0 || projectId is null) { skipped++; continue; }

                var key = BusinessKey(contract.Id, today);
                if (await launcher.GetStateAsync(WorkflowModule, key, ct).ConfigureAwait(false) != WorkflowProcessState.None) { skipped++; continue; }

                var result = await launcher.StartAsync(new WorkflowStartRequest
                {
                    DefinitionKey = DefinitionKey,
                    BusinessModule = WorkflowModule,
                    BusinessKey = key,
                    Title = $"合約 {contract.ContractNo}「{contract.Title}」協力事項逾期處理",
                    InitiatorUserId = pms[0].ToString(),
                    BusinessUrl = $"/sgs.modules.pms/contracts/{contract.Id}",
                    Variables = new Dictionary<string, object?>
                    {
                        ["businessType"] = "PMS_COOP_ESCALATION",
                        ["contractId"] = contract.Id.ToString(),
                        ["projectId"] = projectId.Value.ToString(),
                        ["pmApprovers"] = pms.Select(x => x.ToString()).ToArray(),
                        ["coopOverdueCount"] = overdue
                    }
                }, ct).ConfigureAwait(false);

                if (result.Started) started++;
                else { failed++; logger.LogWarning("[PMS] 合約 {ContractId} 協力逾期自動起單失敗：{Error}", contract.Id, result.Error); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(ex, "[PMS] 合約 {ContractId} 協力逾期掃描失敗。", contract.Id);
            }
        }

        return new(scanned, started, skipped, failed, started >= MaxStartsPerScan ? $"已達單次起單上限 {MaxStartsPerScan}，其餘留待下次掃描。" : null);
    }
}

/// <summary>PMS_AUTO 流程結案處理器：結果已由流程內的動作與時間軸留痕，不需回寫業務資料（冪等的空操作）。</summary>
public sealed class PmsAutomationCompletionHandler : IWorkflowCompletionHandler
{
    public string BusinessModule => PmsAutomationService.WorkflowModule;

    public Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
