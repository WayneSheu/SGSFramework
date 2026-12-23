using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Application.Services;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.REQ.Tests;

internal sealed class FakeGovernance(bool reqEnabled) : IWorkflowGovernanceSettings
{
    public Task<bool> IsContractSeparationRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsCrDualSignoffRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsDfmApprovalRequiredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> IsDfmWorkflowEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task<bool> IsWorkflowEnabledAsync(string moduleCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(reqEnabled && moduleCode == WorkflowModuleKeys.Req);
    public bool DefaultContractSeparationRequired => true;
    public bool DefaultCrDualSignoffRequired => true;
    public bool DefaultDfmApprovalRequired => true;
    public bool DefaultDfmWorkflowEnabled => false;
}

internal sealed class FakeLauncher : IWorkflowLauncher
{
    public List<WorkflowStartRequest> Started { get; } = [];
    public List<string> Withdrawn { get; } = [];
    public Guid LastProcessId { get; private set; }
    public bool IsAvailable => true;
    public Task<bool> HasPublishedDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default)
    {
        Started.Add(request);
        LastProcessId = Guid.NewGuid();
        return Task.FromResult(WorkflowStartResult.Ok(LastProcessId));
    }

    public Task<bool> WithdrawAsync(string businessModule, string businessKey, string byUserId, string? reason, CancellationToken cancellationToken = default)
    {
        Withdrawn.Add(businessKey);
        return Task.FromResult(true);
    }

    public Task<WorkflowProcessState> GetStateAsync(string businessModule, string businessKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(WorkflowProcessState.Running);
}

public sealed class RequirementReviewTests
{
    private static readonly ReqCaller Owner = new(Guid.NewGuid(), "owner", false, "t");
    private static readonly ReqCaller Pm = new(Guid.NewGuid(), "pm", false, "t");
    private static readonly ReqCaller Arch = new(Guid.NewGuid(), "arch", false, "t");
    private static readonly ReqCaller Eng = new(Guid.NewGuid(), "eng", false, "t");
    private static readonly ReqCaller Stranger = new(Guid.NewGuid(), "x", false, "t");
    private static readonly byte[] Rv = [0, 0, 0, 0, 0, 0, 0, 1];
    private static readonly string RvText = Convert.ToBase64String(Rv);

    private static RequirementReviewService Reviews(Fixture f, IWorkflowLauncher? launcher = null, bool wfl = false) =>
        new(f.Db, f.Audit, launcher ?? new NullWorkflowLauncher(), new FakeGovernance(wfl), f.Clock);

    /// <summary>建立可送審的文件：六維度皆確認 + 一筆明確 FR。</summary>
    private static async Task<Guid> ReadyDocumentAsync(Fixture f)
    {
        var doc = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("LIMS 導入", "客戶 A", null, null, null))).Value ?? throw new InvalidOperationException();
        await f.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "檢驗報告", "產生檢驗報告 PDF", 1, "manual"));
        var entity = await f.Db.Documents.FirstAsync(d => d.Id == doc.Id);
        var dims = new RequirementDimensions();
        foreach (var key in DimensionCatalog.Keys)
            dims = dims.With(key, new DimensionValue { Values = [DimensionCatalog.Find(key)?.Options[1].Code ?? string.Empty], State = DimensionState.Confirmed, SourceRef = "manual" });
        entity.DataJson = ReqJson.WriteData(new RequirementDocumentData { Dimensions = dims, Summary = "摘要" });
        entity.RowVersion = Rv;
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        return doc.Id;
    }

    private static SubmitReviewRequest Submit() => new(RvText, Pm.UserId, Arch.UserId, Eng.UserId);

    [Fact]
    public async Task Builtin_Signoff_Freezes_With_Hash_And_Verifies()
    {
        await using var f = new Fixture();
        var reviews = Reviews(f);
        var id = await ReadyDocumentAsync(f);

        var submitted = (await reviews.SubmitAsync(Owner, id, Submit())).Value ?? throw new InvalidOperationException();
        submitted.Status.Should().Be(RequirementDocumentStatus.InReview);
        submitted.HashMatches.Should().BeTrue();
        var hash = submitted.SubmittedHash ?? throw new InvalidOperationException();
        hash.Should().HaveLength(64);

        // 會簽人可看到文件（清單與明細），但不能編輯
        (await f.Documents.SearchAsync(Pm, new DocumentSearchRequest())).TotalCount.Should().Be(1);
        (await f.Documents.GetAsync(Pm, id)).IsSuccess.Should().BeTrue();
        (await f.Documents.GetAsync(Stranger, id)).IsSuccess.Should().BeFalse();
        // 審查中不可編輯
        (await f.Documents.AddItemAsync(Owner, id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "x", "y", 1, null))).Error?.Code.Should().Be("REQ.IN_REVIEW");

        // SoD：送審人不可簽；非指定者不可簽該角色；雜湊不符拒簽
        (await reviews.SignAsync(Owner, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Approve, hash, null))).Error?.Code.Should().Be("REQ.NOT_DESIGNATED");
        (await reviews.SignAsync(Owner, id, new SignoffRequest(SignoffRole.Engineering, SignoffDecision.Approve, hash, null))).Error?.Code.Should().Be("REQ.NOT_DESIGNATED");
        (await reviews.SignAsync(Arch, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Approve, hash, null))).Error?.Code.Should().Be("REQ.NOT_DESIGNATED");
        (await reviews.SignAsync(Pm, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Approve, new string('0', 64), null))).Error?.Code.Should().Be("REQ.HASH_CHANGED");

        (await reviews.SignAsync(Pm, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Approve, hash, "OK"))).Value?.PendingRoles.Should().HaveCount(2);
        (await reviews.SignAsync(Pm, id, new SignoffRequest(SignoffRole.Architect, SignoffDecision.Approve, hash, null))).Error?.Status.Should().BeOneOf(403);
        (await reviews.SignAsync(Arch, id, new SignoffRequest(SignoffRole.Architect, SignoffDecision.Approve, hash, null))).IsSuccess.Should().BeTrue();
        var final = (await reviews.SignAsync(Eng, id, new SignoffRequest(SignoffRole.Engineering, SignoffDecision.Approve, hash, null))).Value ?? throw new InvalidOperationException();
        final.Status.Should().Be(RequirementDocumentStatus.Frozen);
        // 凍結後仍重算目前內容，未變更時須與送審雜湊一致
        final.CurrentHash.Should().Be(hash);
        final.HashMatches.Should().BeTrue();

        var baselines = await reviews.ListBaselinesAsync(Owner, id);
        var b = baselines.Should().ContainSingle().Subject;
        b.Sha256Hash.Should().Be(hash);
        b.IsActive.Should().BeTrue();
        b.BaselineVersion.Should().Be(1);

        var verify = (await reviews.VerifyAsync(Owner, b.Id)).Value ?? throw new InvalidOperationException();
        verify.Valid.Should().BeTrue();
        verify.ComputedHash.Should().Be(hash);

        var full = (await reviews.GetBaselineAsync(Owner, b.Id)).Value ?? throw new InvalidOperationException();
        full.ApprovalsJson.Should().Contain("ProjectManager").And.Contain("Engineering");

        var actions = await f.Db.AuditHistories.Where(a => a.RequirementDocId == id).Select(a => a.Action).ToListAsync();
        actions.Should().Contain([RequirementAuditAction.SubmitReview, RequirementAuditAction.Signoff, RequirementAuditAction.Freeze, RequirementAuditAction.VerifyHash]);
    }

    [Fact]
    public async Task Frozen_Document_Content_Changed_Outside_System_Reports_Mismatch()
    {
        await using var f = new Fixture();
        var reviews = Reviews(f);
        var id = await ReadyDocumentAsync(f);
        var hash = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();
        foreach (var (who, role) in new[] { (Pm, SignoffRole.ProjectManager), (Arch, SignoffRole.Architect), (Eng, SignoffRole.Engineering) })
            await reviews.SignAsync(who, id, new SignoffRequest(role, SignoffDecision.Approve, hash, null));

        // 模擬繞過系統直接改資料庫的需求條目
        f.Db.ChangeTracker.Clear();
        var item = await f.Db.Items.FirstAsync(i => i.RequirementDocId == id);
        item.Title += "（竄改）";
        await f.Db.SaveChangesAsync();

        var status = (await reviews.GetStatusAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        status.Status.Should().Be(RequirementDocumentStatus.Frozen);
        status.CurrentHash.Should().NotBeNull().And.NotBe(hash);
        status.HashMatches.Should().BeFalse();
    }

    [Fact]
    public async Task Tampered_Baseline_Fails_Verification()
    {
        await using var f = new Fixture();
        var reviews = Reviews(f);
        var id = await ReadyDocumentAsync(f);
        var hash = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();
        foreach (var (who, role) in new[] { (Pm, SignoffRole.ProjectManager), (Arch, SignoffRole.Architect), (Eng, SignoffRole.Engineering) })
            await reviews.SignAsync(who, id, new SignoffRequest(role, SignoffDecision.Approve, hash, null));

        // 模擬繞過 trigger 的竄改（InMemory 無 trigger）：改掉一個字
        var baseline = await f.Db.Baselines.FirstAsync();
        baseline.CanonicalPayloadJson = baseline.CanonicalPayloadJson.Replace("檢驗報告", "檢驗報吿", StringComparison.Ordinal);
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        var verify = (await reviews.VerifyAsync(Owner, baseline.Id)).Value ?? throw new InvalidOperationException();
        verify.Valid.Should().BeFalse();
    }

    [Fact]
    public async Task Content_Changed_After_Submit_Is_Rejected_At_Freeze()
    {
        await using var f = new Fixture();
        var reviews = Reviews(f);
        var id = await ReadyDocumentAsync(f);
        var hash = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();

        // 繞過服務層直接改資料（縱深防禦測試）
        var item = await f.Db.Items.FirstAsync(i => i.RequirementDocId == id);
        item.Description = "被偷偷改掉";
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        await reviews.SignAsync(Pm, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Approve, hash, null));
        await reviews.SignAsync(Arch, id, new SignoffRequest(SignoffRole.Architect, SignoffDecision.Approve, hash, null));
        var last = await reviews.SignAsync(Eng, id, new SignoffRequest(SignoffRole.Engineering, SignoffDecision.Approve, hash, null));
        last.Error?.Code.Should().Be("REQ.HASH_MISMATCH");

        f.Db.ChangeTracker.Clear();
        (await f.Db.Documents.FirstAsync(d => d.Id == id)).Status.Should().Be(RequirementDocumentStatus.Draft);
        (await f.Db.Baselines.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Reject_Returns_To_Draft_And_Reopen_Supersedes()
    {
        await using var f = new Fixture();
        var reviews = Reviews(f);
        var id = await ReadyDocumentAsync(f);
        var hash = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();

        (await reviews.SignAsync(Pm, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Reject, hash, null))).Error?.Status.Should().Be(400, "駁回須填原因");
        (await reviews.SignAsync(Pm, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Reject, hash, "範圍不清"))).Value?.Status
            .Should().Be(RequirementDocumentStatus.Draft);

        // 重新送審並凍結 v1
        await ResetRowVersionAsync(f, id);
        hash = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();
        await SignAllAsync(reviews, id, hash);

        // 重新開啟 → 修改 → 再凍結 v2（取代 v1）
        (await reviews.ReopenAsync(Owner, id, new WithdrawRequest(null))).Error?.Status.Should().Be(400);
        (await reviews.ReopenAsync(Owner, id, new WithdrawRequest("客戶追加需求"))).Value?.Status.Should().Be(RequirementDocumentStatus.Draft);
        await f.Documents.AddItemAsync(Owner, id, new ItemInput(RequirementCategory.NFR, MoscowPriority.Should, "效能", "報告 5 秒內產生", 1, "manual"));
        await ResetRowVersionAsync(f, id);
        var hash2 = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();
        hash2.Should().NotBe(hash);
        await SignAllAsync(reviews, id, hash2);

        var baselines = await reviews.ListBaselinesAsync(Owner, id);
        baselines.Should().HaveCount(2);
        var v2 = baselines.Single(b => b.BaselineVersion == 2);
        v2.IsActive.Should().BeTrue();
        v2.DocumentRevision.Should().Be(2);
        v2.SupersedesBaselineId.Should().Be(baselines.Single(b => b.BaselineVersion == 1).Id);

        // 重新開啟但不改內容又送審：沿用 v2，不產生重複雜湊
        await reviews.ReopenAsync(Owner, id, new WithdrawRequest("確認無誤"));
        await ResetRowVersionAsync(f, id);
        var hash3 = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();
        hash3.Should().Be(hash2, "雜湊只涵蓋需求內容，修訂版號不影響");
        await SignAllAsync(reviews, id, hash3);
        var after = await reviews.ListBaselinesAsync(Owner, id);
        after.Should().HaveCount(2);
        after.Single(b => b.IsActive).Id.Should().Be(v2.Id);
    }

    [Fact]
    public async Task Workflow_Path_Starts_Process_And_Completion_Is_Idempotent()
    {
        await using var f = new Fixture();
        var launcher = new FakeLauncher();
        var reviews = Reviews(f, launcher, wfl: true);
        var id = await ReadyDocumentAsync(f);

        (await reviews.SubmitAsync(Owner, id, new SubmitReviewRequest(RvText, Pm.UserId, null, null))).Error?.Status.Should().Be(400, "工作流程需三位會簽人");
        (await reviews.SubmitAsync(Owner, id, new SubmitReviewRequest(RvText, Pm.UserId, Pm.UserId, Eng.UserId))).Error?.Status.Should().Be(400, "同一人不得兼簽");
        (await reviews.SubmitAsync(Owner, id, new SubmitReviewRequest(RvText, Owner.UserId, Arch.UserId, Eng.UserId))).Error?.Status.Should().Be(400, "送審人不得會簽");

        var status = (await reviews.SubmitAsync(Owner, id, Submit())).Value ?? throw new InvalidOperationException();
        status.WorkflowProcessId.Should().Be(launcher.LastProcessId);
        var started = launcher.Started.Should().ContainSingle().Subject;
        started.DefinitionKey.Should().Be("req.baseline.approval");
        started.BusinessKey.Should().Be(id.ToString("N"));
        started.Variables["architectApprovers"].Should().BeEquivalentTo(new[] { Arch.UserId.ToString() });

        // 工作流程中不可走內建會簽
        (await reviews.SignAsync(Pm, id, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Approve, status.SubmittedHash ?? string.Empty, null))).Error?.Code
            .Should().Be("REQ.IN_WORKFLOW");

        var now = DateTimeOffset.UtcNow;
        var steps = new[]
        {
            new WorkflowStepOutcome("pm", "PM 會簽", 1, WorkflowStepResult.Approved, Pm.UserId.ToString(), "pm", null, now),
            new WorkflowStepOutcome("arch", "架構師會簽", 2, WorkflowStepResult.Approved, Arch.UserId.ToString(), "arch", null, now),
            new WorkflowStepOutcome("eng", "研發代表會簽", 3, WorkflowStepResult.Approved, Eng.UserId.ToString(), "eng", "LGTM", now)
        };
        var stale = new WorkflowCompletedEvent(Guid.NewGuid(), "REQ", id.ToString("N"), WorkflowOutcome.Approved, null, "eng", null, now, steps);
        (await reviews.CompleteFromWorkflowAsync(stale)).Value.Should().BeFalse("流程 Id 不符的事件忽略");

        var evt = stale with { ProcessId = launcher.LastProcessId };
        (await reviews.CompleteFromWorkflowAsync(evt)).Value.Should().BeTrue();
        (await reviews.CompleteFromWorkflowAsync(evt)).Value.Should().BeFalse("重送冪等");

        var baseline = (await reviews.ListBaselinesAsync(Owner, id)).Should().ContainSingle().Subject;
        var full = (await reviews.GetBaselineAsync(Owner, baseline.Id)).Value ?? throw new InvalidOperationException();
        full.ApprovalsJson.Should().Contain("workflow").And.Contain("LGTM");
        (await f.Db.Documents.AsNoTracking().FirstAsync(d => d.Id == id)).Status.Should().Be(RequirementDocumentStatus.Frozen);
    }

    [Fact]
    public async Task Workflow_Rejection_And_Withdraw()
    {
        await using var f = new Fixture();
        var launcher = new FakeLauncher();
        var reviews = Reviews(f, launcher, wfl: true);
        var id = await ReadyDocumentAsync(f);
        await reviews.SubmitAsync(Owner, id, Submit());

        var evt = new WorkflowCompletedEvent(launcher.LastProcessId, "REQ", id.ToString("N"), WorkflowOutcome.Rejected, null, "arch", "退回", DateTimeOffset.UtcNow,
            [new WorkflowStepOutcome("arch", "架構師會簽", 2, WorkflowStepResult.Rejected, Arch.UserId.ToString(), "arch", "退回", DateTimeOffset.UtcNow)]);
        (await reviews.CompleteFromWorkflowAsync(evt)).Value.Should().BeTrue();
        (await f.Db.Documents.AsNoTracking().FirstAsync(d => d.Id == id)).Status.Should().Be(RequirementDocumentStatus.Draft);

        await ResetRowVersionAsync(f, id);
        await reviews.SubmitAsync(Owner, id, Submit());
        (await reviews.WithdrawAsync(Stranger, id, new WithdrawRequest(null))).Error?.Status.Should().Be(404);
        (await reviews.WithdrawAsync(Owner, id, new WithdrawRequest("補資料"))).Value?.Status.Should().Be(RequirementDocumentStatus.Draft);
        launcher.Withdrawn.Should().ContainSingle().Which.Should().Be(id.ToString("N"));
    }

    [Fact]
    public async Task Pdfs_Render()
    {
        await using var f = new Fixture();
        var reviews = Reviews(f);
        var id = await ReadyDocumentAsync(f);
        var options = new ScenarioOptions(new ScenarioOption("完整稽核", "記錄每次修改", "成本高"), new ScenarioOption("不記錄", "", "不符 ISO 17025"), new ScenarioOption("關鍵欄位", "", null));
        f.Db.ChangeTracker.Clear();
        var hash = (await reviews.SubmitAsync(Owner, id, Submit())).Value?.SubmittedHash ?? throw new InvalidOperationException();
        await SignAllAsync(reviews, id, hash);

        var export = new ReqExportService(f.Db, reviews, f.Documents, f.Files, f.Audit, f.Clock, NullLogger<ReqExportService>.Instance);
        var baseline = (await reviews.ListBaselinesAsync(Owner, id)).Single();
        var pdf = (await export.GetBaselinePdfAsync(Owner, baseline.Id)).Value ?? throw new InvalidOperationException();
        pdf.Content.Take(4).Should().Equal("%PDF"u8.ToArray());
        pdf.FileName.Should().EndWith("_baseline_v1.pdf");

        var dto = (await f.Documents.GetAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        var checklist = ReqPdfRenderer.RenderChecklist(dto with
        {
            Clarifications = [new ClarificationDto(Guid.NewGuid(), null, null, "deployment_env", "部署在哪？", options, "以地端報價", "b", null, ClarificationStatus.Answered, true, 1)]
        }, openOnly: false, DateTimeOffset.UtcNow);
        checklist.Take(4).Should().Equal("%PDF"u8.ToArray());
    }

    private static async Task SignAllAsync(RequirementReviewService reviews, Guid id, string hash)
    {
        foreach (var (who, role) in new[] { (Pm, SignoffRole.ProjectManager), (Arch, SignoffRole.Architect), (Eng, SignoffRole.Engineering) })
        {
            var r = await reviews.SignAsync(who, id, new SignoffRequest(role, SignoffDecision.Approve, hash, null));
            r.IsSuccess.Should().BeTrue(r.Error?.Detail);
        }
    }

    /// <summary>InMemory 不會自動產生 rowversion：測試中手動設回固定值。</summary>
    private static async Task ResetRowVersionAsync(Fixture f, Guid id)
    {
        f.Db.ChangeTracker.Clear();
        var doc = await f.Db.Documents.FirstAsync(d => d.Id == id);
        doc.RowVersion = Rv;
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
    }
}
