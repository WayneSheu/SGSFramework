using Microsoft.EntityFrameworkCore;
using SGS.Modules.QTN.Application.Contracts;
using SGS.Modules.QTN.Application.Rules;
using SGS.Modules.QTN.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.QTN.Application.Services;

/// <summary>
/// 報價審批改走工作流程（M3-4）：審批關卡（ApprovalStep）與毛利燈號路徑維持由 QTN 產生並顯示，
/// 「誰簽」交給工作流程（各角色簽核人以流程變數帶入），結案後回寫關卡、狀態與稽核；送審時凍結的內容雜湊在回寫前再驗一次。
/// </summary>
public sealed partial class QuoteService
{
    /// <summary>工作流程鍵（由 SGS.Modules.WFL 內建種子建立）</summary>
    public const string WorkflowDefinitionKey = "qtn.quote.approval";

    /// <summary>工作流程中的來源模組代碼</summary>
    public const string WorkflowModule = WorkflowModuleKeys.Qtn;

    /// <summary>各審批角色在流程定義中的節點代碼</summary>
    public static string NodeOf(ApprovalRole role) => role switch
    {
        ApprovalRole.TechLead => "tl",
        ApprovalRole.SalesManager => "sm",
        ApprovalRole.PmoDirector => "pmo",
        ApprovalRole.Cfo => "cfo",
        ApprovalRole.Ceo => "ceo",
        _ => "legal"
    };

    /// <summary>業務單號含審批輪次：重新送審後，舊輪次遲到的結案事件不會誤套用</summary>
    public static string WorkflowKey(Guid quoteId, int cycle) => $"{quoteId:N}-{cycle}";

    private IWorkflowLauncher? InstalledLauncher() =>
        services?.GetService(typeof(IWorkflowLauncher)) is IWorkflowLauncher { IsAvailable: true } l ? l : null;

    private async Task<IWorkflowLauncher?> WorkflowLauncherAsync(CancellationToken ct)
    {
        if (services?.GetService(typeof(IWorkflowGovernanceSettings)) is not IWorkflowGovernanceSettings governance) return null;
        if (!await governance.IsWorkflowEnabledAsync(WorkflowModuleKeys.Qtn, ct).ConfigureAwait(false)) return null;
        if (InstalledLauncher() is not { } launcher) return null;
        return await launcher.HasPublishedDefinitionAsync(WorkflowDefinitionKey, ct).ConfigureAwait(false) ? launcher : null;
    }

    private async Task<bool> InWorkflowAsync(QuoteVersion q, CancellationToken ct) =>
        q.Status == QuoteStatus.PendingApproval
        && InstalledLauncher() is { } launcher
        && await launcher.GetStateAsync(WorkflowModule, WorkflowKey(q.Id, q.ApprovalCycle), ct).ConfigureAwait(false) == WorkflowProcessState.Running;

    private async Task<WorkflowStartRequest> BuildStartRequestAsync(QuoteVersion q, QtnCaller caller, MarginEvaluation evaluation, CancellationToken ct)
    {
        var o = q.Opportunity!;
        var assignments = await db.ApproverAssignments.AsNoTracking().Select(a => new { a.Role, a.UserId }).ToListAsync(ct).ConfigureAwait(false);
        string[] Users(ApprovalRole role) => role == ApprovalRole.TechLead
            ? o.Members.Where(m => m.Role == OpportunityRole.TechLead).Select(m => m.UserId.ToString()).Distinct().ToArray()
            : assignments.Where(a => a.Role == role).Select(a => a.UserId.ToString()).Distinct().ToArray();

        var variables = new Dictionary<string, object?>
        {
            ["businessType"] = "QTN_QUOTE",
            ["quoteNo"] = q.QuoteNo,
            ["version"] = q.VersionLabel,
            ["cycle"] = q.ApprovalCycle,
            ["light"] = evaluation.Light.ToString(),
            ["finalPrice"] = q.FinalPrice,
            ["marginRate"] = q.MarginRate,
            ["specialApproval"] = q.SpecialApproval,
            ["specialApprovalReason"] = q.SpecialApproval ? q.SpecialApprovalReason : null,
            ["needsPmo"] = evaluation.Route.Contains(ApprovalRole.PmoDirector),
            ["needsCfo"] = evaluation.Route.Contains(ApprovalRole.Cfo),
            ["needsLegal"] = evaluation.Route.Contains(ApprovalRole.Legal)
        };
        foreach (var role in Enum.GetValues<ApprovalRole>()) variables[$"{NodeOf(role)}Approvers"] = Users(role);

        return new WorkflowStartRequest
        {
            DefinitionKey = WorkflowDefinitionKey,
            BusinessModule = WorkflowModule,
            BusinessKey = WorkflowKey(q.Id, q.ApprovalCycle),
            Title = $"報價 {q.QuoteNo} {q.VersionLabel}「{q.Title}」審批（{MarginLightPolicy.LightName(evaluation.Light)}）",
            InitiatorUserId = caller.UserId.ToString(),
            InitiatorName = caller.Name,
            BusinessUrl = $"/sgs.modules.qtn/quotes/{q.Id}",
            Variables = variables
        };
    }

    /// <summary>起單失敗：復原為草稿（解除鎖定、移除本輪關卡、輪次回退）。</summary>
    private async Task RevertSubmitAsync(Guid quoteId, int cycle, QtnCaller caller, string? reason, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var q = await db.QuoteVersions.Include(x => x.ApprovalSteps).FirstOrDefaultAsync(x => x.Id == quoteId, ct).ConfigureAwait(false);
        if (q is null || q.Status != QuoteStatus.PendingApproval || q.ApprovalCycle != cycle) return;

        db.ApprovalSteps.RemoveRange(q.ApprovalSteps.Where(s => s.Cycle == cycle));
        q.ApprovalCycle = Math.Max(0, cycle - 1);
        q.Status = QuoteStatus.Draft;
        q.IsLocked = false;
        q.ContentHash = null;
        q.SubmittedBy = null;
        q.SubmittedAt = null;
        q.UpdatedBy = caller.Name;
        q.UpdatedAtUtc = clock.GetUtcNow();
        AddLog(q, QuoteLogAction.Updated, caller, $"送審已復原：無法啟動簽核流程（{reason}）");
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// 工作流程結案回呼（冪等）：驗輪次與內容雜湊 → 依流程各關結果回寫審批關卡與稽核 → 核准／退件。
    /// 雜湊不符＝內容被動過，一律作廢為退件並留稽核。
    /// </summary>
    internal async Task ApplyWorkflowOutcomeAsync(WorkflowCompletedEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Outcome == WorkflowOutcome.Withdrawn) return;

        var parts = e.BusinessKey.Split('-', 2);
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var quoteId) || !int.TryParse(parts[1], out var cycle)) return;

        var q = await db.QuoteVersions
            .Include(x => x.Opportunity!).ThenInclude(o => o.Members)
            .Include(x => x.Opportunity!).ThenInclude(o => o.Customer)
            .Include(x => x.WbsItems).ThenInclude(w => w.Allocations)
            .Include(x => x.Expenses).Include(x => x.Milestones).Include(x => x.Clauses).Include(x => x.SlaLevels)
            .Include(x => x.ApprovalSteps).Include(x => x.Attachments)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == quoteId, ct).ConfigureAwait(false);
        if (q is null || q.Status != QuoteStatus.PendingApproval || q.ApprovalCycle != cycle) return;

        var now = clock.GetUtcNow();
        var tag = $"（工作流程 {e.ProcessId.ToString("N")[..8]}）";
        QtnCaller Actor(string? id, string? name) =>
            new(Guid.TryParse(id, out var uid) ? uid : Guid.Empty, name ?? id ?? "工作流程", null, QuoteFieldAccess.Full, false, false);

        var pending = q.ApprovalSteps.Where(s => s.Cycle == cycle && s.State == ApprovalStepState.Pending).OrderBy(s => s.Seq).ToList();
        var hash = QuoteCalculator.ComputeHash(q);
        var finisher = Actor(e.DecidedByUserId, e.DecidedByName);

        if (!string.Equals(hash, q.ContentHash, StringComparison.Ordinal))
        {
            foreach (var s in pending) s.State = ApprovalStepState.Cancelled;
            q.Status = QuoteStatus.Rejected;
            AddLog(q, QuoteLogAction.Rejected, finisher, $"{tag}報價內容與送審時不一致，審批結果已作廢，請通知系統管理員檢查稽核紀錄。");
            q.UpdatedBy = finisher.Name;
            q.UpdatedAtUtc = now;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        void Decide(ApprovalStep step, WorkflowStepOutcome? outcome, bool approve, string? fallbackComment)
        {
            var actor = outcome is null ? finisher : Actor(outcome.DecidedByUserId, outcome.DecidedByName);
            step.State = approve ? ApprovalStepState.Approved : ApprovalStepState.Rejected;
            step.DecidedBy = actor.UserId;
            step.DecidedByName = actor.Name;
            step.DecidedAt = outcome?.DecidedAtUtc ?? now;
            step.Comment = MasterDataService.Clean($"{tag}{outcome?.Comment ?? fallbackComment}");
            step.ContentHash = hash;
            step.UpdatedBy = actor.Name;
            step.UpdatedAtUtc = now;
            AddLog(q, approve ? QuoteLogAction.Approved : QuoteLogAction.Rejected, actor, step.Comment, step.Role);
        }

        var steps = e.Steps ?? [];
        WorkflowStepOutcome? OutcomeOf(ApprovalStep s) => steps.LastOrDefault(x => x.NodeId == NodeOf(s.Role));

        if (e.Outcome == WorkflowOutcome.Approved)
        {
            foreach (var s in pending) Decide(s, OutcomeOf(s), approve: true, fallbackComment: null);
            q.Status = QuoteStatus.Approved;
            q.ApprovedAt = now;
            AddLog(q, QuoteLogAction.FullyApproved, finisher, $"{tag}全部審批關卡核准，報價成為正式報價單。");
        }
        else
        {
            // 退件：依流程中被退的關卡定位；找不到則算在目前關卡
            var rejected = steps.LastOrDefault(x => x.Result != WorkflowStepResult.Approved);
            var target = pending.FirstOrDefault(s => rejected is not null && NodeOf(s.Role) == rejected.NodeId) ?? pending.FirstOrDefault();
            foreach (var s in pending.Where(s => s.Seq < (target?.Seq ?? 0))) Decide(s, OutcomeOf(s), approve: true, fallbackComment: null);
            if (target is not null) Decide(target, rejected, approve: false, fallbackComment: e.FinalComment ?? "工作流程退件");
            foreach (var s in pending.Where(s => s.State == ApprovalStepState.Pending)) s.State = ApprovalStepState.Cancelled;
            q.Status = QuoteStatus.Rejected;
        }

        q.UpdatedBy = finisher.Name;
        q.UpdatedAtUtc = now;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 併發下已被處理：交由 Outbox 重送時以狀態判斷為冪等
            db.ChangeTracker.Clear();
            return;
        }

        var approved = q.Status == QuoteStatus.Approved;
        db.ChangeTracker.Clear();
        await NotifyMembersAsync(quoteId, approved ? "已核准" : "已退件", steps.LastOrDefault(x => x.Result != WorkflowStepResult.Approved)?.Comment, ct).ConfigureAwait(false);
    }
}

/// <summary>工作流程結案處理器（BusinessModule = QTN）：由 SGS.Modules.WFL 的 Outbox 投遞，冪等。</summary>
public sealed class QuoteWorkflowCompletionHandler(QuoteService quotes) : IWorkflowCompletionHandler
{
    public string BusinessModule => QuoteService.WorkflowModule;

    public Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default) =>
        quotes.ApplyWorkflowOutcomeAsync(completed, cancellationToken);
}
