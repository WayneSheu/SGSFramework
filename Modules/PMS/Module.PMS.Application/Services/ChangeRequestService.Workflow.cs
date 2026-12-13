using Microsoft.EntityFrameworkCore;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>
/// CR 內部簽核改走工作流程（M3-3）：只把「PM＋Tech Lead」內部簽核交給工作流程；
/// 客戶簽核（外部人員、PM 代錄、須附證明）維持 PMS 原機制。簽核對象仍是決策當下固化的內容雜湊。
/// </summary>
public sealed partial class ChangeRequestService
{
    /// <summary>工作流程鍵：CR 內部簽核（由 SGS.Modules.WFL 內建種子建立）</summary>
    public const string WorkflowDefinitionKey = "pms.cr.approval";

    /// <summary>工作流程中的來源模組代碼</summary>
    public const string WorkflowModule = WorkflowModuleKeys.PmsCr;

    // 流程定義中各簽核關卡的節點代碼（雙簽時 pm → tl；停用雙簽時單一 any 關）
    internal const string PmNode = "pm";
    internal const string TechLeadNode = "tl";
    internal const string AnyNode = "any";

    /// <summary>業務單號含內容雜湊前綴：重新決策（內容雜湊改變）後，舊流程遲到的結案事件不會誤套用</summary>
    public static string WorkflowKey(Guid crId, string contentHash) =>
        $"{crId:N}-{(contentHash.Length > 12 ? contentHash[..12] : contentHash)}";

    private async Task<IWorkflowLauncher?> WorkflowLauncherAsync(CancellationToken ct)
    {
        if (!await governance.IsWorkflowEnabledAsync(WorkflowModuleKeys.PmsCr, ct).ConfigureAwait(false)) return null;
        if (InstalledLauncher() is not { } launcher) return null;
        return await launcher.HasPublishedDefinitionAsync(WorkflowDefinitionKey, ct).ConfigureAwait(false) ? launcher : null;
    }

    private IWorkflowLauncher? InstalledLauncher() =>
        services?.GetService(typeof(IWorkflowLauncher)) is IWorkflowLauncher { IsAvailable: true } l ? l : null;

    private async Task<bool> InWorkflowAsync(ChangeRequest cr, CancellationToken ct) =>
        !string.IsNullOrEmpty(cr.ContentHash)
        && InstalledLauncher() is { } launcher
        && await launcher.GetStateAsync(WorkflowModule, WorkflowKey(cr.Id, cr.ContentHash), ct).ConfigureAwait(false) == WorkflowProcessState.Running;

    private async Task<WorkflowStartRequest> BuildStartRequestAsync(CrContext c, Guid userId, string actor, CancellationToken ct)
    {
        var cr = c.Cr;
        string[] Ids(RaciRole role) => c.Members.Where(m => m.Role == role).Select(m => m.UserId.ToString()).Distinct().ToArray();
        var pm = Ids(RaciRole.Pm);
        var tl = Ids(RaciRole.TechLead);

        return new WorkflowStartRequest
        {
            DefinitionKey = WorkflowDefinitionKey,
            BusinessModule = WorkflowModule,
            BusinessKey = WorkflowKey(cr.Id, cr.ContentHash ?? string.Empty),
            Title = $"CR {cr.CrNo}「{cr.Title}」內部簽核",
            InitiatorUserId = userId.ToString(),
            InitiatorName = actor,
            BusinessUrl = $"/sgs.modules.pms/change-requests/{cr.Id}",
            Variables = new Dictionary<string, object?>
            {
                ["businessType"] = "PMS_CR",
                ["crNo"] = cr.CrNo,
                ["kind"] = cr.Kind.ToString(),
                ["decision"] = cr.Decision?.ToString(),
                ["dualSignoff"] = await governance.IsCrDualSignoffRequiredAsync(ct).ConfigureAwait(false),
                ["pmApprovers"] = pm,
                ["techLeadApprovers"] = tl,
                ["anyApprovers"] = pm.Concat(tl).Distinct().ToArray(),
                // 決策者（PM）本人也要簽核，與內建簽核一致；同一人不得兼簽兩關
                ["allowSelfApproval"] = true
            }
        };
    }

    /// <summary>起單失敗時復原決策：回到待決策並清除決策與內容雜湊，PM 可重新決策。</summary>
    private async Task RevertDecisionAsync(Guid crId, Guid userId, string actor, string reason, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var cr = await db.ChangeRequests.FirstOrDefaultAsync(x => x.Id == crId, ct).ConfigureAwait(false);
        if (cr is null || cr.Status != CrStatus.PendingSign) return;

        ClearDecision(cr);
        var now = clock.GetUtcNow();
        Touch(cr, actor, now);
        db.CrEvents.Add(NewEvent(cr.Id, CrEventType.Decided, $"決策已復原：{reason}", userId, actor, now));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
    }

    private static void ClearDecision(ChangeRequest cr)
    {
        cr.Status = CrStatus.PendingDecision;
        cr.Decision = null;
        cr.DecisionRationale = null;
        cr.NewReleaseDate = null;
        cr.SwappedOutItems = null;
        cr.QuoteAmount = null;
        cr.DecidedBy = null;
        cr.DecidedAt = null;
        cr.ContentHash = null;
    }

    /// <summary>
    /// 工作流程結案回呼（冪等）：核准→把每位簽核人寫成簽核紀錄（沿用內容雜湊與唯一索引），內部簽核齊備且不需客戶簽核時核准並掛帳合約；
    /// 客戶 CR 內部簽核完成後仍待客戶簽核（PM 代錄）。駁回→退回待決策，PM 可調整後重新決策。
    /// </summary>
    internal async Task ApplyWorkflowOutcomeAsync(WorkflowCompletedEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Outcome == WorkflowOutcome.Withdrawn) return;
        if (!TryParseWorkflowKey(e.BusinessKey, out var crId, out var hashPrefix)) return;

        var cr = await db.ChangeRequests.Include(x => x.Signoffs).Include(x => x.Assessment).FirstOrDefaultAsync(x => x.Id == crId, ct).ConfigureAwait(false);
        if (cr is null || cr.Status != CrStatus.PendingSign || string.IsNullOrEmpty(cr.ContentHash)
            || !cr.ContentHash.StartsWith(hashPrefix, StringComparison.OrdinalIgnoreCase)) return;

        var now = clock.GetUtcNow();
        var decidedBy = ParseUserId(e.DecidedByUserId);
        var decidedName = e.DecidedByName ?? e.DecidedByUserId ?? "工作流程";
        var tag = $"（工作流程 {e.ProcessId.ToString("N")[..8]}）";

        if (e.Outcome == WorkflowOutcome.Rejected)
        {
            var rejected = (e.Steps ?? []).LastOrDefault(s => s.Result != WorkflowStepResult.Approved);
            var comment = string.IsNullOrWhiteSpace(rejected?.Comment ?? e.FinalComment) ? "工作流程駁回" : (rejected?.Comment ?? e.FinalComment)!.Trim();
            ClearDecision(cr);
            Touch(cr, decidedName, now);
            db.CrEvents.Add(NewEvent(cr.Id, CrEventType.Reopened, $"{tag}內部簽核被駁回，退回待決策（{comment}）", decidedBy, decidedName, now));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        var project = await db.Projects.AsNoTracking().Include(p => p.Members).FirstOrDefaultAsync(p => p.Id == cr.ProjectId, ct).ConfigureAwait(false);
        var members = project?.Members.Select(m => (m.UserId, m.RaciRole)).ToList() ?? [];

        var recorded = cr.Signoffs.Select(s => s.Role).ToHashSet();
        foreach (var s in (e.Steps ?? []).Where(s => s.Result == WorkflowStepResult.Approved).OrderBy(s => s.StepOrder))
        {
            var signer = ParseUserId(s.DecidedByUserId);
            var role = s.NodeId switch
            {
                PmNode => CrSignRole.Pm,
                TechLeadNode => CrSignRole.TechLead,
                _ => CrSignoffRules.RoleOf(signer, members) ?? CrSignRole.Pm
            };
            // 單關（停用雙簽）若簽核人兩種角色都是，依 PM 優先；已記錄的角色不重複寫入
            if (!recorded.Add(role)) continue;

            var name = s.DecidedByName ?? s.DecidedByUserId ?? "工作流程";
            db.CrSignoffs.Add(new CrSignoff
            {
                Id = Guid.NewGuid(), ChangeRequestId = cr.Id, Role = role, SignerUserId = signer, SignerName = name,
                ContentHash = cr.ContentHash, SignedAt = s.DecidedAtUtc ?? now, IsProxy = false,
                Comment = Truncate($"{tag}{s.Comment}".Trim(), 1000)
            });
            db.CrEvents.Add(NewEvent(cr.Id, CrEventType.Signed, Join($"{RoleLabel(role)}簽核（工作流程）", s.Comment), signer, name, s.DecidedAtUtc ?? now));
        }

        // 內部簽核已由工作流程完成：以「只需任一內部簽核人」的標準判斷（雙簽時兩角色皆已記錄，結果相同），客戶 CR 仍須客戶簽核
        if (CrSignoffRules.IsComplete(cr.Kind, recorded, dualSignoff: false))
        {
            cr.Status = CrStatus.Approved;
            db.CrEvents.Add(NewEvent(cr.Id, CrEventType.Approved, $"{tag}簽核齊備，CR 已核准；請依決策調整排程並更新 SRS／API 規格", decidedBy, decidedName, now));
            await ContractCrHook.TryRecordAsync(db, cr, decidedName, now, ct).ConfigureAwait(false);
        }
        else
        {
            db.CrEvents.Add(NewEvent(cr.Id, CrEventType.Signed, $"{tag}內部簽核完成，待客戶簽核（由 PM 代錄）", decidedBy, decidedName, now));
        }

        Touch(cr, decidedName, now);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // 併發下已被寫入：視為冪等重送
            db.ChangeTracker.Clear();
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static Guid ParseUserId(string? value) => Guid.TryParse(value, out var id) ? id : Guid.Empty;

    private static bool TryParseWorkflowKey(string key, out Guid crId, out string hashPrefix)
    {
        crId = Guid.Empty;
        hashPrefix = string.Empty;
        var parts = key.Split('-', 2);
        if (parts.Length != 2 || parts[1].Length == 0 || !Guid.TryParseExact(parts[0], "N", out crId)) return false;
        hashPrefix = parts[1];
        return true;
    }
}

/// <summary>工作流程結案處理器（BusinessModule = PMS_CR）：由 SGS.Modules.WFL 的 Outbox 投遞，冪等。</summary>
public sealed class CrWorkflowCompletionHandler(ChangeRequestService changeRequests) : IWorkflowCompletionHandler
{
    public string BusinessModule => ChangeRequestService.WorkflowModule;

    public Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default) =>
        changeRequests.ApplyWorkflowOutcomeAsync(completed, cancellationToken);
}
