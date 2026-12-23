using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Options;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Application.Services;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.ProjectContracts;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.REQ.Tests;

internal sealed class FakeTaskWriteback(int status = 200) : IRequirementTaskWriteback
{
    public List<RequirementTaskRequest> Calls { get; } = [];
    public bool IsAvailable => true;

    public Task<IntegrationResult<RequirementTaskBatchResult>> WriteAsync(RequirementTaskRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add(request);
        if (status != 200) return Task.FromResult(IntegrationResult<RequirementTaskBatchResult>.Failure("下游錯誤", status));
        var tasks = request.Epics.SelectMany(e => new[] { e.TempId }.Concat(e.Tickets.Select(t => t.TempId)))
            .Select(id => new RequirementTaskResult(id, Guid.NewGuid(), Calls.Count > 1, null)).ToList();
        return Task.FromResult(IntegrationResult<RequirementTaskBatchResult>.Success(new RequirementTaskBatchResult(tasks, 1, [])));
    }
}

internal sealed class FakeQuoteDraft : IRequirementQuoteDraft
{
    public List<RequirementQuoteRequest> Calls { get; } = [];
    public bool IsAvailable => true;

    public Task<IntegrationResult<RequirementQuoteResult>> CreateDraftAsync(RequirementQuoteRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add(request);
        return Task.FromResult(IntegrationResult<RequirementQuoteResult>.Success(new RequirementQuoteResult(Guid.NewGuid(), "Q-2026-0001", false)));
    }
}

internal sealed class FakeProjectLookup(Guid memberId, params MeetingProjectInfo[] rows) : IMeetingProjectLookup
{
    public bool IsAvailable => true;

    public Task<IReadOnlyList<MeetingProjectInfo>> SearchAsync(Guid userId, bool viewAll, string? keyword, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MeetingProjectInfo>>(viewAll || userId == memberId ? rows : []);

    public Task<IReadOnlyDictionary<Guid, MeetingProjectInfo>> GetManyAsync(Guid userId, bool viewAll, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, MeetingProjectInfo>>(
            (viewAll || userId == memberId ? rows : []).Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id));
}

internal sealed class FakeOpportunityLookup(Guid memberId, params RequirementOpportunityInfo[] rows) : IRequirementOpportunityLookup
{
    public bool IsAvailable => true;

    public Task<IReadOnlyList<RequirementOpportunityInfo>> SearchAsync(Guid userId, string? keyword, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RequirementOpportunityInfo>>(userId == memberId ? rows : []);

    public Task<IReadOnlyDictionary<Guid, RequirementOpportunityInfo>> GetManyAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, RequirementOpportunityInfo>>(
            (userId == memberId ? rows : []).Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id));
}

internal sealed class FakeCrIntake : IChangeRequestIntake
{
    public List<ChangeRequestIntakeRequest> Calls { get; } = [];
    public bool IsAvailable => true;
    public ChangeRequestOutcome? Outcome { get; set; } = ChangeRequestOutcome.InProgress;

    public Task<ChangeRequestState?> GetStateAsync(Guid projectId, Guid changeRequestId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Outcome is { } o ? new ChangeRequestState(changeRequestId, "PRJ-CR-001", o, o.ToString()) : null);

    public Task<IntegrationResult<ChangeRequestIntakeResult>> CreateAsync(ChangeRequestIntakeRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add(request);
        return Task.FromResult(IntegrationResult<ChangeRequestIntakeResult>.Success(new ChangeRequestIntakeResult(Guid.NewGuid(), "PRJ-CR-001", false)));
    }
}

internal sealed class FakeVectorStore(bool enabled, bool fail = false) : IAnythingLlmClient
{
    public int Calls { get; private set; }
    public string? LastText { get; private set; }
    public bool IsEnabled => enabled;

    public Task<string> UpsertBaselineAsync(string title, string text, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default)
    {
        Calls++;
        LastText = text;
        return fail ? throw new AnythingLlmException("無法連線 AnythingLLM。") : Task.FromResult("custom-documents/req.json");
    }
}

public sealed class ReqDownstreamTests
{
    private static readonly ReqCaller Owner = new(Guid.NewGuid(), "owner", false, "t");
    private static readonly ReqCaller Pm = new(Guid.NewGuid(), "pm", false, "t");
    private static readonly ReqCaller Arch = new(Guid.NewGuid(), "arch", false, "t");
    private static readonly ReqCaller Eng = new(Guid.NewGuid(), "eng", false, "t");
    private static readonly ReqCaller Stranger = new(Guid.NewGuid(), "x", false, "t");
    private static readonly Guid ProjectId = Guid.NewGuid();
    private static readonly Guid OpportunityId = Guid.NewGuid();

    private const string PlanJson = """
        {"epics":[{"temp_id":"E1","title":"檢驗報告","description":"報告產出","tickets":[
          {"temp_id":"T1","title":"報告 API","description":"驗收：API 回傳 PDF","track":"backend","story_points":3,"blocked_by_temp_ids":[],"requirement_item_codes":["FR-001"]},
          {"temp_id":"T2","title":"報告畫面","description":"驗收：可下載","track":"FRONTEND","story_points":2,"blocked_by_temp_ids":["T1"],"requirement_item_codes":["FR-001"]}]}]}
        """;

    private const string ScopeJson = """
        {"findings":[
          {"source_ref":"txt2","verdict":"NewRequirement","matched_item_codes":["FR-001","FR-999"],"confidence":4,"rationale":"基準未包含行動 App。"},
          {"source_ref":"txt1","verdict":"WithinScope","matched_item_codes":["FR-001"],"confidence":5,"rationale":"已涵蓋"},
          {"source_ref":"txt9","verdict":"OutOfScope","matched_item_codes":[],"confidence":5,"rationale":"幻覺參照"},
          {"source_ref":"txt3","verdict":"OutOfScope","matched_item_codes":[],"confidence":2,"rationale":"信心不足"}]}
        """;

    private static string Respond(IEnumerable<ChatMessage> messages)
    {
        var system = messages.First().Text;
        return system.Contains("敏捷", StringComparison.Ordinal) ? PlanJson
            : system.Contains("範疇", StringComparison.Ordinal) ? ScopeJson
            : system.Contains("Mermaid", StringComparison.Ordinal) ? "```mermaid\nflowchart TD\n  A[\"申請\"] --> B[\"審核\"]\n```"
            : "{}";
    }

    private sealed class Harness : IAsyncDisposable
    {
        public Harness(FakeTaskWriteback? writeback = null, FakeVectorStore? vector = null, FakeProjectLookup? projects = null, FakeOpportunityLookup? opportunities = null)
        {
            F = new Fixture(new StubChatClient(Respond), projects: projects, opportunities: opportunities);
            Writeback = writeback ?? new FakeTaskWriteback();
            Vector = vector ?? new FakeVectorStore(enabled: false);
            Downstream = new ReqDownstreamService(F.Db, F.Ai, F.Scheduler, Writeback, Quote, F.Links, new ReqBaselineChangeService(F.Db, Cr, F.Audit, F.Clock), F.Audit, F.Clock, NullLogger<ReqDownstreamService>.Instance);
            Scope = new ReqScopeService(F.Db, Downstream, F.Ai, F.Scheduler, new NullMeetingTranscriptSource(), Cr, F.Audit, F.Options, F.Clock, NullLogger<ReqScopeService>.Instance);
            Artifacts = new ReqArtifactService(F.Db, F.Documents, F.Ai, F.Scheduler, F.Audit, F.Clock, NullLogger<ReqArtifactService>.Instance);
            Interactive = new ReqInteractiveJobService(F.Db, Artifacts, Downstream, Scope, F.Queue, F.Ai, F.Options, F.Clock, NullLogger<ReqInteractiveJobService>.Instance);
            Dispatcher = new ReqOutboxDispatcher(F.Db, Writeback, Quote, Vector,
                new StaticOptionsMonitor<AnythingLlmOptions>(new AnythingLlmOptions { MaxRetries = 2 }), F.Clock, NullLogger<ReqOutboxDispatcher>.Instance);
        }

        public Fixture F { get; }
        public FakeTaskWriteback Writeback { get; }
        public FakeQuoteDraft Quote { get; } = new();
        public FakeCrIntake Cr { get; } = new();
        public FakeVectorStore Vector { get; }
        public ReqDownstreamService Downstream { get; }
        public ReqScopeService Scope { get; }
        public ReqArtifactService Artifacts { get; }
        public ReqInteractiveJobService Interactive { get; }
        public ReqOutboxDispatcher Dispatcher { get; }

        public ValueTask DisposeAsync() => F.DisposeAsync();
    }

    /// <summary>建立文件（一筆含 PERT 的 Must FR、一筆排除項、一題已接受假設）並走完內建三方會簽凍結。</summary>
    private static async Task<Guid> FrozenDocumentAsync(Harness h, bool linked = true)
    {
        var f = h.F;
        var doc = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("LIMS 導入", "客戶 A", linked ? ProjectId : null, linked ? OpportunityId : null, null))).Value ?? throw new InvalidOperationException();
        await f.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "檢驗報告", "產生檢驗報告 PDF", 1, "manual", 2, 4, 9));
        await f.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.OutOfScope, MoscowPriority.Wont, "行動 App", "不含行動 App", 1, "manual"));
        var added = await f.Documents.AddClarificationAsync(Owner, doc.Id, new ClarificationInput(null, DimensionCatalog.Keys.First(), "部署環境？",
            new ScenarioOptions(new ScenarioOption("地端", "x", "y"), new ScenarioOption("雲端", "x", "y"), new ScenarioOption("混合", "x", "y")), "採地端部署"));
        added.Error.Should().BeNull();
        var clar = await f.Db.Clarifications.AsNoTracking().FirstAsync(c => c.RequirementDocId == doc.Id);
        (await f.Documents.AnswerClarificationAsync(Owner, doc.Id, clar.Id, new AnswerClarificationRequest(null, null, AcceptAssumption: true))).Error.Should().BeNull();

        var entity = await f.Db.Documents.FirstAsync(d => d.Id == doc.Id);
        var dims = new RequirementDimensions();
        foreach (var key in DimensionCatalog.Keys)
            dims = dims.With(key, new DimensionValue { Values = [DimensionCatalog.Find(key)?.Options[1].Code ?? string.Empty], State = DimensionState.Confirmed, SourceRef = "manual" });
        entity.DataJson = ReqJson.WriteData(new RequirementDocumentData { Dimensions = dims, Summary = "摘要" });
        await f.Db.SaveChangesAsync();

        await FreezeAsync(h, doc.Id);
        return doc.Id;
    }

    /// <summary>重新開啟、異動條目後再凍結成新版基準。</summary>
    private static async Task ReviseAsync(Harness h, Guid id, Func<DocumentDto, Task> edit)
    {
        var reviews = new RequirementReviewService(h.F.Db, h.F.Audit, new NullWorkflowLauncher(), new FakeGovernance(false), h.F.Clock);
        (await reviews.ReopenAsync(Owner, id, new WithdrawRequest("客戶變更"))).Error.Should().BeNull();
        await edit((await h.F.Documents.GetAsync(Owner, id)).Value ?? throw new InvalidOperationException());
        await FreezeAsync(h, id);
    }

    private static async Task FreezeAsync(Harness h, Guid docId)
    {
        var f = h.F;
        var entity = await f.Db.Documents.FirstAsync(d => d.Id == docId);
        entity.RowVersion = [0, 0, 0, 0, 0, 0, 0, 1];
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        var reviews = new RequirementReviewService(f.Db, f.Audit, new NullWorkflowLauncher(), new FakeGovernance(false), f.Clock);
        var submitted = (await reviews.SubmitAsync(Owner, docId, new SubmitReviewRequest(Convert.ToBase64String(entity.RowVersion), Pm.UserId, Arch.UserId, Eng.UserId))).Value
            ?? throw new InvalidOperationException("submit failed");
        var hash = submitted.SubmittedHash ?? throw new InvalidOperationException();
        await reviews.SignAsync(Pm, docId, new SignoffRequest(SignoffRole.ProjectManager, SignoffDecision.Approve, hash, null));
        await reviews.SignAsync(Arch, docId, new SignoffRequest(SignoffRole.Architect, SignoffDecision.Approve, hash, null));
        var final = (await reviews.SignAsync(Eng, docId, new SignoffRequest(SignoffRole.Engineering, SignoffDecision.Approve, hash, null))).Value ?? throw new InvalidOperationException();
        final.Status.Should().Be(RequirementDocumentStatus.Frozen);
        f.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Freeze_Enqueues_Vector_Sync_Which_Is_Marked_Disabled_When_Off()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        (await h.F.Db.OutboxMessages.CountAsync(m => m.Type == ReqOutboxDispatcher.VectorSyncEventType)).Should().Be(1);

        await h.Dispatcher.DispatchPendingAsync(10, default);
        var baseline = await h.F.Db.Baselines.AsNoTracking().SingleAsync(b => b.RequirementDocId == id);
        baseline.VectorSyncStatus.Should().Be(VectorSyncStatus.Disabled);
        h.Vector.Calls.Should().Be(0);
        (await h.F.Db.OutboxMessages.CountAsync(m => m.ProcessedOnUtc == null)).Should().Be(0);
    }

    [Fact]
    public async Task Vector_Sync_Uploads_Baseline_And_Retries_Then_Fails()
    {
        await using (var ok = new Harness(vector: new FakeVectorStore(enabled: true)))
        {
            var id = await FrozenDocumentAsync(ok);
            await ok.Dispatcher.DispatchPendingAsync(10, default);
            var b = await ok.F.Db.Baselines.AsNoTracking().SingleAsync(x => x.RequirementDocId == id);
            b.VectorSyncStatus.Should().Be(VectorSyncStatus.Synced);
            b.VectorDocId.Should().Be("custom-documents/req.json");
            ok.Vector.LastText.Should().Contain("FR-001").And.Contain(b.Sha256Hash).And.Contain("採地端部署");
        }

        await using var bad = new Harness(vector: new FakeVectorStore(enabled: true, fail: true));
        var docId = await FrozenDocumentAsync(bad);
        await bad.Dispatcher.DispatchPendingAsync(10, default);
        (await bad.F.Db.Baselines.AsNoTracking().SingleAsync(x => x.RequirementDocId == docId)).VectorSyncStatus.Should().Be(VectorSyncStatus.Pending);
        var msg = await bad.F.Db.OutboxMessages.SingleAsync();
        msg.ScheduledAtUtc = null; // 略過退避等待
        await bad.F.Db.SaveChangesAsync();
        await bad.Dispatcher.DispatchPendingAsync(10, default);
        var failed = await bad.F.Db.Baselines.AsNoTracking().SingleAsync(x => x.RequirementDocId == docId);
        failed.VectorSyncStatus.Should().Be(VectorSyncStatus.Failed);
        failed.VectorSyncAttempts.Should().Be(2);
        (await bad.F.Db.OutboxMessages.SingleAsync()).IsDead.Should().BeTrue();
    }

    [Fact]
    public async Task Ticket_Plan_Generate_Validate_Push_And_Dispatch()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);

        (await h.Downstream.GenerateTicketPlanAsync(Stranger, id)).Error?.Status.Should().Be(404);
        var plan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        plan.Plan.Epics.Should().ContainSingle().Which.Tickets.Should().HaveCount(2);
        plan.Plan.Epics[0].Tickets[0].Track.Should().Be("BACKEND"); // 正規化
        plan.Issues.Should().NotContain(i => i.Severity == "error");
        plan.TotalStoryPoints.Should().Be(5);

        // 人工改成 8 點（違反 INVEST）→ 可存但不能推送
        var bad = plan.Plan with { Epics = [plan.Plan.Epics[0] with { Tickets = [plan.Plan.Epics[0].Tickets[0] with { StoryPoints = 8 }, plan.Plan.Epics[0].Tickets[1]] }] };
        var saved = (await h.Downstream.UpdateTicketPlanAsync(Owner, plan.ArtifactId, new UpdateTicketPlanRequest(bad with { BaselineId = Guid.NewGuid() }))).Value ?? throw new InvalidOperationException();
        saved.BaselineId.Should().Be(plan.BaselineId); // 不採用用戶端的基準 Id
        saved.Issues.Should().Contain(i => i.Severity == "error" && i.Message.Contains("8 點", StringComparison.Ordinal));
        (await h.Downstream.PushTicketsAsync(Owner, id, new PushTicketsRequest(plan.ArtifactId, null, new DateOnly(2027, 1, 4)))).Error?.Code.Should().Be("REQ.PLAN_INVALID");

        await h.Downstream.UpdateTicketPlanAsync(Owner, plan.ArtifactId, new UpdateTicketPlanRequest(plan.Plan));
        var push = (await h.Downstream.PushTicketsAsync(Owner, id, new PushTicketsRequest(plan.ArtifactId, null, new DateOnly(2027, 1, 4)))).Value ?? throw new InvalidOperationException();
        push.Status.Should().Be(PushStatus.Pending);
        push.TargetId.Should().Be(ProjectId);
        (await h.Downstream.PushTicketsAsync(Owner, id, new PushTicketsRequest(plan.ArtifactId, null, new DateOnly(2027, 1, 4)))).Error?.Code.Should().Be("REQ.PUSH_IN_PROGRESS");

        await h.Dispatcher.DispatchPendingAsync(10, default);
        var call = h.Writeback.Calls.Should().ContainSingle().Subject;
        call.ProjectId.Should().Be(ProjectId);
        call.Epics[0].Tickets[1].BlockedByTempIds.Should().Equal("T1");
        call.BaselineSha256.Should().HaveLength(64);
        var pushes = (await h.Downstream.ListPushesAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        pushes.Single().Status.Should().Be(PushStatus.Succeeded);
        pushes.Single().ResultSummary.Should().Contain("工單 3/3");

        var actions = await h.F.Db.AuditHistories.Where(a => a.RequirementDocId == id).Select(a => a.Action).ToListAsync();
        actions.Should().Contain(RequirementAuditAction.TicketPush);
    }

    [Fact]
    public async Task Push_Client_Error_Fails_Without_Retry_And_Server_Error_Retries()
    {
        await using var forbidden = new Harness(new FakeTaskWriteback(403));
        var id = await FrozenDocumentAsync(forbidden);
        var plan = (await forbidden.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        await forbidden.Downstream.PushTicketsAsync(Owner, id, new PushTicketsRequest(plan.ArtifactId, null, new DateOnly(2027, 1, 4)));
        await forbidden.Dispatcher.DispatchPendingAsync(10, default);
        var p = await forbidden.F.Db.Pushes.AsNoTracking().SingleAsync();
        p.Status.Should().Be(PushStatus.Failed);
        p.Error.Should().Be("下游錯誤");
        (await forbidden.F.Db.OutboxMessages.SingleAsync(m => m.Type == ReqDownstreamService.PushEventType)).ProcessedOnUtc.Should().NotBeNull();

        await using var unavailable = new Harness(new FakeTaskWriteback(503));
        var id2 = await FrozenDocumentAsync(unavailable);
        var plan2 = (await unavailable.Downstream.GenerateTicketPlanAsync(Owner, id2)).Value ?? throw new InvalidOperationException();
        await unavailable.Downstream.PushTicketsAsync(Owner, id2, new PushTicketsRequest(plan2.ArtifactId, null, new DateOnly(2027, 1, 4)));
        await unavailable.Dispatcher.DispatchPendingAsync(10, default);
        var p2 = await unavailable.F.Db.Pushes.AsNoTracking().SingleAsync();
        p2.Status.Should().Be(PushStatus.Pending);
        p2.Attempts.Should().Be(1);
        var msg = await unavailable.F.Db.OutboxMessages.SingleAsync(m => m.Type == ReqDownstreamService.PushEventType);
        msg.ProcessedOnUtc.Should().BeNull();
        msg.RetryCount.Should().Be(1);
        msg.ScheduledAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task Quote_Push_Maps_Baseline_To_Pert_Items_Assumptions_And_Exclusions()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        var push = (await h.Downstream.PushQuoteAsync(Owner, id, new PushQuoteRequest(null))).Value ?? throw new InvalidOperationException();
        push.Target.Should().Be(PushTarget.QtnQuote);
        await h.Dispatcher.DispatchPendingAsync(10, default);

        var req = h.Quote.Calls.Should().ContainSingle().Subject;
        req.OpportunityId.Should().Be(OpportunityId);
        req.Items.Should().HaveCount(2);
        req.Items[0].ParentKey.Should().BeNull();
        req.Items[0].MostLikelyDays.Should().Be(0);
        var leaf = req.Items[1];
        leaf.ParentKey.Should().Be(req.Items[0].Key);
        (leaf.OptimisticDays, leaf.MostLikelyDays, leaf.PessimisticDays).Should().Be((2m, 4m, 9m));
        leaf.RequirementItemCode.Should().Be("FR-001");
        req.Assumptions.Should().ContainSingle().Which.Should().Contain("採地端部署");
        req.OutOfScope.Should().ContainSingle().Which.Should().Contain("行動 App");
        (await h.F.Db.Pushes.AsNoTracking().SingleAsync()).Status.Should().Be(PushStatus.Succeeded);
    }

    [Fact]
    public async Task Downstream_Requires_Frozen_Document()
    {
        await using var h = new Harness();
        var doc = (await h.F.Documents.CreateAsync(Owner, new CreateDocumentRequest("草稿", null, ProjectId, OpportunityId, null))).Value ?? throw new InvalidOperationException();
        (await h.Downstream.PushQuoteAsync(Owner, doc.Id, new PushQuoteRequest(null))).Error?.Code.Should().Be("REQ.NOT_FROZEN");
        (await h.Downstream.GenerateTicketPlanAsync(Owner, doc.Id)).Error?.Code.Should().Be("REQ.NOT_FROZEN");
        (await h.Scope.CheckAsync(Owner, doc.Id, new ScopeCheckRequest("x", null))).Error?.Code.Should().Be("REQ.NOT_FROZEN");
    }

    [Fact]
    public async Task Scope_Check_Filters_Findings_And_Opens_Cr_Or_Ignores()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        (await h.Scope.CheckAsync(Owner, id, new ScopeCheckRequest(null, null))).Error?.Status.Should().Be(400);

        var result = (await h.Scope.CheckAsync(Owner, id, new ScopeCheckRequest("今天確認報告格式\n客戶希望加做行動 App 查詢報告\n其他閒聊", null))).Value
            ?? throw new InvalidOperationException();
        result.BlocksChecked.Should().Be(3);
        var finding = result.Items.Should().ContainSingle().Subject; // WithinScope、幻覺參照、低信心都被濾掉
        finding.SourceRef.Should().Be("txt2");
        finding.Excerpt.Should().Be("客戶希望加做行動 App 查詢報告"); // 以原文取代模型改寫
        finding.MatchedItemCodes.Should().Equal("FR-001"); // 基準外代碼移除
        finding.Verdict.Should().Be(ScopeVerdict.NewRequirement);

        (await h.Scope.OpenChangeRequestAsync(Stranger, finding.Id)).Error?.Status.Should().Be(404);
        var opened = (await h.Scope.OpenChangeRequestAsync(Owner, finding.Id)).Value ?? throw new InvalidOperationException();
        opened.Disposition.Should().Be(ScopeDisposition.CrCreated);
        opened.ChangeRequestNo.Should().Be("PRJ-CR-001");
        var cr = h.Cr.Calls.Should().ContainSingle().Subject;
        cr.ProjectId.Should().Be(ProjectId);
        cr.FindingId.Should().Be(finding.Id);
        cr.Description.Should().Contain("SHA-256").And.Contain("FR-001");
        (await h.Scope.OpenChangeRequestAsync(Owner, finding.Id)).Error?.Code.Should().Be("REQ.FINDING_DISPOSED");

        var again = (await h.Scope.CheckAsync(Owner, id, new ScopeCheckRequest("a\n客戶要行動 App", null))).Value ?? throw new InvalidOperationException();
        var second = again.Items.Single();
        (await h.Scope.IgnoreAsync(Owner, second.Id, new DisposeFindingRequest(" "))).Error?.Status.Should().Be(400);
        (await h.Scope.IgnoreAsync(Owner, second.Id, new DisposeFindingRequest("已在合約附件"))).Value?.Disposition.Should().Be(ScopeDisposition.Ignored);
        (await h.Scope.ListAsync(Owner, id, pendingOnly: true)).Value.Should().BeEmpty();
        (await h.Scope.ListAsync(Owner, id, pendingOnly: false)).Value.Should().HaveCount(2);
    }

    [Fact]
    public async Task Link_Options_Are_Limited_To_Caller_Even_For_Req_Admin()
    {
        await using var h = new Harness(projects: new FakeProjectLookup(Owner.UserId, new MeetingProjectInfo(ProjectId, "SGS", "LIMS")),
            opportunities: new FakeOpportunityLookup(Owner.UserId, new RequirementOpportunityInfo(OpportunityId, "OP-2026-001", "導入案", "客戶 A", true)));

        (await h.F.Links.SearchProjectsAsync(Owner, null)).Should().ContainSingle().Which.Code.Should().Be("SGS");
        (await h.F.Links.SearchOpportunitiesAsync(Owner, null)).Should().ContainSingle().Which.Note.Should().Contain("客戶 A").And.Contain("已有報價");
        (await h.F.Links.SearchProjectsAsync(Stranger with { ViewAllProjects = true }, null)).Should().BeEmpty("REQ 全域檢視權不代表看得到 PMS 專案");
    }

    [Fact]
    public async Task Invisible_Project_Or_Opportunity_Cannot_Be_Linked_Or_Pushed()
    {
        await using var h = new Harness(projects: new FakeProjectLookup(Owner.UserId, new MeetingProjectInfo(ProjectId, "SGS", "LIMS")),
            opportunities: new FakeOpportunityLookup(Owner.UserId, new RequirementOpportunityInfo(OpportunityId, "OP-2026-001", "導入案", "客戶 A", false)));

        (await h.F.Documents.CreateAsync(Owner, new CreateDocumentRequest("x", null, Guid.NewGuid(), null, null))).Error?.Status.Should().Be(400);
        (await h.F.Documents.CreateAsync(Owner, new CreateDocumentRequest("x", null, null, Guid.NewGuid(), null))).Error?.Status.Should().Be(400);

        var id = await FrozenDocumentAsync(h);
        var plan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        (await h.Downstream.PushTicketsAsync(Owner, id, new PushTicketsRequest(plan.ArtifactId, Guid.NewGuid(), new DateOnly(2027, 1, 4)))).Error?.Status.Should().Be(400);
        (await h.Downstream.PushQuoteAsync(Owner, id, new PushQuoteRequest(Guid.NewGuid()))).Error?.Status.Should().Be(400);
        (await h.F.Db.Pushes.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Unlinked_Frozen_Document_Uses_Last_Pushed_Project_For_Cr_Without_Changing_Hash()
    {
        await using var h = new Harness(projects: new FakeProjectLookup(Owner.UserId, new MeetingProjectInfo(ProjectId, "SGS", "LIMS")));
        var id = await FrozenDocumentAsync(h, linked: false);
        var check = (await h.Scope.CheckAsync(Owner, id, new ScopeCheckRequest("a\n客戶要行動 App", null))).Value ?? throw new InvalidOperationException();
        var finding = check.Items.Single();

        // 尚未推送：沒有可用的專案
        (await h.Scope.OpenChangeRequestAsync(Owner, finding.Id)).Error?.Status.Should().Be(400);
        (await h.Downstream.GetLinksAsync(Owner, id)).Value.Should().Be(new DocumentLinksDto(null, null, null, null));

        var plan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        (await h.Downstream.PushTicketsAsync(Owner, id, new PushTicketsRequest(plan.ArtifactId, ProjectId, new DateOnly(2027, 1, 4)))).Error.Should().BeNull();
        (await h.Scope.OpenChangeRequestAsync(Owner, finding.Id)).Error?.Status.Should().Be(400, "推送尚未完成");
        await h.Dispatcher.DispatchPendingAsync(10, default);

        (await h.Downstream.ListPushesAsync(Owner, id)).Value.Should().ContainSingle().Which.TargetName.Should().Be("SGS · LIMS");
        (await h.Downstream.GetLinksAsync(Owner, id)).Value?.CrProject?.Name.Should().Be("LIMS");
        (await h.Downstream.GetLinksAsync(Stranger, id)).Error?.Status.Should().Be(404);
        (await h.Scope.OpenChangeRequestAsync(Owner, finding.Id)).Error.Should().BeNull();
        h.Cr.Calls.Should().ContainSingle().Which.ProjectId.Should().Be(ProjectId);

        var reviews = new RequirementReviewService(h.F.Db, h.F.Audit, new NullWorkflowLauncher(), new FakeGovernance(false), h.F.Clock);
        (await reviews.GetStatusAsync(Owner, id)).Value?.HashMatches.Should().BeTrue("推送不得改動凍結內容");
    }

    private static async Task PushAsync(Harness h, Guid id)
    {
        var plan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        (await h.Downstream.PushTicketsAsync(Owner, id, new PushTicketsRequest(plan.ArtifactId, null, new DateOnly(2027, 1, 4)))).Error.Should().BeNull();
        await h.Dispatcher.DispatchPendingAsync(10, default);
    }

    [Fact]
    public async Task New_Baseline_Needs_An_Approved_Cr_And_Only_Covers_Changes()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        var first = (await h.Downstream.GetBaselineChangeAsync(Owner, id, null)).Value ?? throw new InvalidOperationException();
        (first.FromBaselineId, first.CanPush).Should().Be((null, true), "首次推送不需要變更單");
        (await h.Downstream.OpenBaselineChangeRequestAsync(Owner, id, new OpenBaselineChangeRequest(null, true))).Error?.Code.Should().Be("REQ.NO_PREVIOUS_PUSH");
        var fullPlan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        fullPlan.Plan.ComparedBaselineId.Should().BeNull();
        await PushAsync(h, id);

        await ReviseAsync(h, id, async d =>
        {
            var item = d.Items.Single(i => i.ItemCode == "FR-001");
            (await h.F.Documents.UpdateItemAsync(Owner, id, item.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "檢驗報告", "產生 PDF 與 Excel", 1, "manual", 2, 4, 9))).Error.Should().BeNull();
        });

        var change = (await h.Downstream.GetBaselineChangeAsync(Owner, id, null)).Value ?? throw new InvalidOperationException();
        (change.FromVersion, change.ToVersion, change.CanPush).Should().Be((1, 2, false));
        change.Diff.Items.Should().ContainSingle().Which.Fields.Should().ContainSingle().Which.After.Should().Be("產生 PDF 與 Excel");
        (await h.Downstream.GetBaselineChangeAsync(Stranger, id, null)).Error?.Status.Should().Be(404);

        // 另一個專案沒有先前推送，視為首次
        (await h.Downstream.GetBaselineChangeAsync(Owner, id, Guid.NewGuid())).Value?.FromBaselineId.Should().BeNull();

        var plan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        plan.Plan.ComparedBaselineId.Should().Be(change.FromBaselineId);
        plan.Issues.Should().NotContain(i => i.Severity == "error");
        var push = new PushTicketsRequest(plan.ArtifactId, null, new DateOnly(2027, 2, 1));
        (await h.Downstream.PushTicketsAsync(Owner, id, push)).Error?.Code.Should().Be("REQ.CR_NOT_APPROVED");
        (await h.Downstream.PushTicketsAsync(Owner, id, push with { ProjectId = Guid.NewGuid() })).Error?.Code.Should().Be("REQ.PLAN_STALE", "差異計畫不可推到首次推送的專案");

        var opened = (await h.Downstream.OpenBaselineChangeRequestAsync(Owner, id, new OpenBaselineChangeRequest(null, true))).Value ?? throw new InvalidOperationException();
        opened.ChangeRequest?.CrNo.Should().Be("PRJ-CR-001");
        opened.CanPush.Should().BeFalse();
        await h.Downstream.OpenBaselineChangeRequestAsync(Owner, id, new OpenBaselineChangeRequest(null, true));
        var call = h.Cr.Calls.Should().ContainSingle("重複開立沿用既有的單").Subject;
        (call.Origin, call.FindingId, call.CustomerInitiated).Should().Be((ChangeRequestOrigin.BaselineChange, change.ToBaselineId, true));
        call.Description.Should().Contain("產生檢驗報告 PDF → 產生 PDF 與 Excel").And.Contain("SHA-256");

        foreach (var outcome in new ChangeRequestOutcome?[] { ChangeRequestOutcome.InProgress, ChangeRequestOutcome.Rejected, ChangeRequestOutcome.Deferred, ChangeRequestOutcome.Cancelled, null })
        {
            h.Cr.Outcome = outcome;
            (await h.Downstream.PushTicketsAsync(Owner, id, push)).Error?.Code.Should().Be("REQ.CR_NOT_APPROVED", $"狀態 {outcome}");
        }
        h.Cr.Outcome = ChangeRequestOutcome.Approved;
        (await h.Downstream.PushTicketsAsync(Owner, id, push)).Error.Should().BeNull();
        await h.Dispatcher.DispatchPendingAsync(10, default);
        h.Writeback.Calls.Should().HaveCount(2);

        // 推送後仍與 v1 比對，補推沿用同一張單
        (await h.Downstream.GetBaselineChangeAsync(Owner, id, null)).Value?.FromVersion.Should().Be(1);
        var pushes = (await h.Downstream.ListPushesAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        pushes.Single(p => p.Target == PushTarget.PmsChangeRequest).ResultId.Should().Be(opened.ChangeRequest?.Id);
    }

    [Fact]
    public async Task Cancelled_Cr_Can_Be_Reopened()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        await PushAsync(h, id);
        await ReviseAsync(h, id, async _ =>
            await h.F.Documents.AddItemAsync(Owner, id, new ItemInput(RequirementCategory.FR, MoscowPriority.Should, "匯出", "匯出清單", 1, "manual")));
        await h.Downstream.OpenBaselineChangeRequestAsync(Owner, id, new OpenBaselineChangeRequest(null, false));
        h.Cr.Outcome = ChangeRequestOutcome.Cancelled;
        (await h.Downstream.OpenBaselineChangeRequestAsync(Owner, id, new OpenBaselineChangeRequest(null, false))).Error.Should().BeNull();
        h.Cr.Calls.Should().HaveCount(2);

        // AI 對應到未變動的 FR-001：差異計畫視為錯誤，避免重複建立既有工單
        var plan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        plan.Issues.Should().Contain(i => i.Severity == "error" && i.Message.Contains("此次變更範圍", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Removed_Item_Lists_Existing_Tickets_And_Needs_No_Plan()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        await PushAsync(h, id);
        await ReviseAsync(h, id, async d =>
        {
            await h.F.Documents.UpdateItemAsync(Owner, id, d.Items.Single(i => i.ItemCode == "FR-001").Id,
                new ItemInput(RequirementCategory.FR, MoscowPriority.Wont, "檢驗報告", "產生檢驗報告 PDF", 1, "manual", 2, 4, 9));
            await h.F.Documents.AddItemAsync(Owner, id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "儀表板", "顯示進度", 1, "manual"));
        });
        var change = (await h.Downstream.GetBaselineChangeAsync(Owner, id, null)).Value ?? throw new InvalidOperationException();
        change.AffectedTickets.Select(t => t.Title).Should().Equal("報告 API", "報告畫面");
        change.Diff.Items.Where(i => i.NeedsTicket).Select(i => i.Code).Should().Equal("FR-002");
    }

    [Fact]
    public async Task Reverting_To_A_Pushed_Baseline_Does_Not_Reuse_Old_Ticket_Ids()
    {
        await using var h = new Harness();
        h.Cr.Outcome = ChangeRequestOutcome.Approved;
        var id = await FrozenDocumentAsync(h);
        await PushAsync(h, id);
        async Task DescribeAs(DocumentDto d, string text) => (await h.F.Documents.UpdateItemAsync(Owner, id, d.Items.Single(i => i.ItemCode == "FR-001").Id,
            new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "檢驗報告", text, 1, "manual", 2, 4, 9))).Error.Should().BeNull();
        await ReviseAsync(h, id, d => DescribeAs(d, "改為 Excel"));
        await h.Downstream.OpenBaselineChangeRequestAsync(Owner, id, new OpenBaselineChangeRequest(null, true));
        await PushAsync(h, id);
        await ReviseAsync(h, id, d => DescribeAs(d, "產生檢驗報告 PDF"));

        var change = (await h.Downstream.GetBaselineChangeAsync(Owner, id, null)).Value ?? throw new InvalidOperationException();
        (change.FromVersion, change.ToVersion).Should().Be((2, 1));
        var plan = (await h.Downstream.GenerateTicketPlanAsync(Owner, id)).Value ?? throw new InvalidOperationException();
        plan.Plan.Epics[0].Tickets.Select(t => t.TempId).Should().Equal("R2-T1", "R2-T2");
        plan.Issues.Should().NotContain(i => i.Severity == "error");
    }

    [Fact]
    public void Ticket_Rules_Detect_Cycles_Unknown_Refs_And_Coverage()
    {
        var baseline = new BaselineSnapshot("REQ-1", "t", null, null, null, null,
            [new BaselineItem("FR-001", "FR", "Must", "a", "a", 1, 2, 3), new BaselineItem("FR-002", "FR", "Must", "b", "b", null, null, null)], []);
        TicketPlanTicket T(string id, int sp, params string[] deps) =>
            new() { TempId = id, Title = id, Track = "BACKEND", StoryPoints = sp, BlockedByTempIds = [.. deps], RequirementItemCodes = ["FR-001"] };
        var plan = new TicketPlan { Epics = [new TicketPlanEpic { TempId = "E1", Title = "e", Tickets = [T("A", 1, "B"), T("B", 2, "C"), T("C", 3, "A"), T("D", 6, "Z"), T("E 1", 1)] }] };

        var issues = TicketPlanRules.Validate(plan, baseline);
        issues.Should().Contain(i => i.Severity == "error" && i.Message.Contains("循環", StringComparison.Ordinal));
        issues.Should().Contain(i => i.Message.Contains("「Z」不存在", StringComparison.Ordinal));
        issues.Should().Contain(i => i.Message.Contains("6 點", StringComparison.Ordinal));
        issues.Should().Contain(i => i.Message.Contains("「E 1」格式不正確", StringComparison.Ordinal));
        issues.Should().Contain(i => i.Severity == "warning" && i.Message.Contains("FR-002", StringComparison.Ordinal));
        TicketPlanRules.FindCycle(plan.Epics[0].Tickets).Should().Equal("A", "B", "C", "A");
    }

    [Fact]
    public void Quote_Rules_Require_Pert_On_In_Scope_Items()
    {
        var baseline = new BaselineSnapshot("REQ-1", "t", null, null, null, null,
            [new BaselineItem("FR-001", "FR", "Must", "a", "a", 1, 2, 3), new BaselineItem("NFR-001", "NFR", "Should", "b", "b", null, null, null)], []);
        var (_, _, _, errors) = QuoteDraftRules.Build(baseline);
        errors.Should().ContainSingle().Which.Should().Contain("NFR-001");
    }

    // ---------------------------------- 長時間 AI 操作：202 + 背景作業 ----------------------------------

    [Fact]
    public async Task Ticket_Plan_Submit_Returns_Queued_Job_Without_Calling_Ai_Then_Run_Succeeds_With_Result_Id()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);

        var submitted = (await h.Interactive.SubmitTicketPlanAsync(Owner, id, null)).Value ?? throw new InvalidOperationException();
        submitted.Status.Should().Be(AiJobStatus.Queued);
        submitted.Kind.Should().Be(AiJobKind.TicketBreakdown);
        (await h.F.Db.Artifacts.CountAsync(a => a.Kind == ArtifactKind.TicketPlan)).Should().Be(0, "送出時不得同步呼叫 AI");
        h.F.Queue.InteractiveReader.TryRead(out var queued).Should().BeTrue();
        queued.Should().Be(submitted.Id);

        await h.Interactive.RunAsync(submitted.Id, default);
        var job = (await h.F.Jobs.GetJobAsync(Owner, submitted.Id)).Value ?? throw new InvalidOperationException();
        job.Status.Should().Be(AiJobStatus.Succeeded);
        job.ResultId.Should().NotBeNull();
        (await h.Downstream.GetTicketPlanAsync(Owner, job.ResultId.GetValueOrDefault())).Value.Should().NotBeNull();
        (await h.F.Db.AiJobs.CountAsync(j => j.Kind == AiJobKind.TicketBreakdown)).Should().Be(1, "背景執行沿用同一筆作業，不重複建立");
    }

    [Fact]
    public async Task Duplicate_Active_Job_Is_Rejected_And_Idempotency_Key_Returns_Same_Job()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);

        var first = (await h.Interactive.SubmitTicketPlanAsync(Owner, id, "key-1")).Value ?? throw new InvalidOperationException();
        (await h.Interactive.SubmitTicketPlanAsync(Owner, id, "key-1")).Value?.Id.Should().Be(first.Id);
        (await h.Interactive.SubmitTicketPlanAsync(Owner, id, "key-2")).Error?.Code.Should().Be("REQ.JOB_IN_PROGRESS");
        (await h.Interactive.SubmitTicketPlanAsync(Owner, id, "x".PadRight(65, 'x'))).Error?.Status.Should().Be(400);
    }

    [Fact]
    public async Task Submit_Checks_Permission_And_Ai_Availability_Before_Queueing()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        (await h.Interactive.SubmitTicketPlanAsync(Stranger, id, null)).Error?.Status.Should().Be(404);

        await using var off = new Fixture(aiEnabled: false);
        var offInteractive = new ReqInteractiveJobService(off.Db, h.Artifacts, h.Downstream, h.Scope, off.Queue, off.Ai, off.Options, off.Clock,
            NullLogger<ReqInteractiveJobService>.Instance);
        (await offInteractive.SubmitTicketPlanAsync(Owner, id, null)).Error?.Code.Should().Be("REQ.AI_DISABLED");
        (await h.Interactive.SubmitArtifactAsync(Owner, id, new GenerateArtifactRequest(ArtifactKind.Mermaid, "gantt"), null)).Error?.Status.Should().Be(400);
    }

    [Fact]
    public async Task Run_Marks_Job_Failed_With_The_Service_Error_When_Document_Not_Frozen()
    {
        await using var h = new Harness();
        var doc = (await h.F.Documents.CreateAsync(Owner, new CreateDocumentRequest("草稿", "客戶", ProjectId, OpportunityId, null))).Value ?? throw new InvalidOperationException();

        var submitted = (await h.Interactive.SubmitTicketPlanAsync(Owner, doc.Id, null)).Value ?? throw new InvalidOperationException();
        await h.Interactive.RunAsync(submitted.Id, default);

        var job = (await h.F.Jobs.GetJobAsync(Owner, submitted.Id)).Value ?? throw new InvalidOperationException();
        job.Status.Should().Be(AiJobStatus.Failed);
        job.Error.Should().NotBeNullOrWhiteSpace();
        job.ResultId.Should().BeNull();
    }

    [Fact]
    public async Task Scope_Check_Pasted_Text_Is_Never_Stored_In_Job_Parameters()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        const string secretText = "今天確認報告格式\n客戶希望加做行動 App 查詢報告-機密-9527\n其他閒聊";

        var submitted = (await h.Interactive.SubmitScopeCheckAsync(Owner, id, new ScopeCheckRequest(secretText, null), null)).Value ?? throw new InvalidOperationException();
        var row = await h.F.Db.AiJobs.AsNoTracking().SingleAsync(j => j.Id == submitted.Id);
        row.ParametersJson.Should().NotContain("9527").And.NotContain("行動 App");

        await h.Interactive.RunAsync(submitted.Id, default);
        (await h.F.Jobs.GetJobAsync(Owner, submitted.Id)).Value?.Status.Should().Be(AiJobStatus.Succeeded);
        (await h.Scope.ListAsync(Owner, id, pendingOnly: false)).Value.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Scope_Check_Job_Without_Its_In_Memory_Text_Fails_Instead_Of_Hanging()
    {
        await using var h = new Harness();
        var id = await FrozenDocumentAsync(h);
        var submitted = (await h.Interactive.SubmitScopeCheckAsync(Owner, id, new ScopeCheckRequest("客戶要行動 App", null), null)).Value ?? throw new InvalidOperationException();
        h.F.Queue.TakePastedText(submitted.Id).Should().NotBeNull(); // 模擬服務重啟：原文已不在記憶體

        await h.Interactive.RunAsync(submitted.Id, default);
        var job = (await h.F.Jobs.GetJobAsync(Owner, submitted.Id)).Value ?? throw new InvalidOperationException();
        job.Status.Should().Be(AiJobStatus.Failed);
        job.Error.Should().Contain("原文");
    }

    [Fact]
    public async Task Artifact_Job_Creates_Diagram_And_Self_Correction_Reuses_Job_Mechanism()
    {
        await using var h = new Harness();
        var doc = (await h.F.Documents.CreateAsync(Owner, new CreateDocumentRequest("流程", "客戶", ProjectId, OpportunityId, null))).Value ?? throw new InvalidOperationException();
        await h.F.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "申請", "申請單送審", 1, "manual"));

        var submitted = (await h.Interactive.SubmitArtifactAsync(Owner, doc.Id, new GenerateArtifactRequest(ArtifactKind.Mermaid, null), null)).Value ?? throw new InvalidOperationException();
        await h.Interactive.RunAsync(submitted.Id, default);
        var job = (await h.F.Jobs.GetJobAsync(Owner, submitted.Id)).Value ?? throw new InvalidOperationException();
        job.Status.Should().Be(AiJobStatus.Succeeded);
        var artifactId = job.ResultId ?? throw new InvalidOperationException();
        (await h.Artifacts.GetAsync(Owner, artifactId)).Value?.Content.Should().StartWith("flowchart");

        var fix = (await h.Interactive.SubmitSelfCorrectAsync(Owner, artifactId, new SelfCorrectRequest("Parse error on line 2"), null)).Value ?? throw new InvalidOperationException();
        fix.Kind.Should().Be(AiJobKind.SelfCorrect);
        await h.Interactive.RunAsync(fix.Id, default);
        var fixed1 = (await h.F.Jobs.GetJobAsync(Owner, fix.Id)).Value ?? throw new InvalidOperationException();
        fixed1.Status.Should().Be(AiJobStatus.Succeeded);
        fixed1.ResultId.Should().Be(artifactId);
        (await h.Artifacts.GetAsync(Owner, artifactId)).Value?.SelfCorrections.Should().Be(1);
    }

    [Fact]
    public async Task Use_Case_Diagram_Is_Accepted_As_A_Flowchart_And_Titled()
    {
        await using var h = new Harness();
        var doc = (await h.F.Documents.CreateAsync(Owner, new CreateDocumentRequest("流程", "客戶", ProjectId, OpportunityId, null))).Value ?? throw new InvalidOperationException();
        await h.F.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "申請", "申請單送審", 1, "manual"));

        var submitted = (await h.Interactive.SubmitArtifactAsync(Owner, doc.Id, new GenerateArtifactRequest(ArtifactKind.Mermaid, "useCaseDiagram"), null)).Value ?? throw new InvalidOperationException();
        await h.Interactive.RunAsync(submitted.Id, default);
        var job = (await h.F.Jobs.GetJobAsync(Owner, submitted.Id)).Value ?? throw new InvalidOperationException();
        job.Status.Should().Be(AiJobStatus.Succeeded);
        var artifact = (await h.Artifacts.GetAsync(Owner, job.ResultId ?? throw new InvalidOperationException())).Value ?? throw new InvalidOperationException();
        artifact.Title.Should().StartWith("Use Case 圖");
        artifact.Content.Should().StartWith("flowchart");

        var bad = await h.Interactive.SubmitArtifactAsync(Owner, doc.Id, new GenerateArtifactRequest(ArtifactKind.Mermaid, "pieChart"), null);
        bad.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Use_Case_Prompt_Asks_For_Actors_UseCases_And_System_Boundary()
    {
        await using var h = new Harness();
        var created = (await h.F.Documents.CreateAsync(Owner, new CreateDocumentRequest("流程", "客戶", ProjectId, OpportunityId, null))).Value ?? throw new InvalidOperationException();
        var doc = (await h.F.Documents.GetAsync(Owner, created.Id)).Value ?? throw new InvalidOperationException();

        var text = SGS.Modules.REQ.Application.Ai.ReqArtifactPrompts.DiagramUser(doc, "useCaseDiagram");

        text.Should().Contain("flowchart LR").And.Contain("subgraph").And.Contain("參與者");
    }
}

internal sealed class StaticOptionsMonitor<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
