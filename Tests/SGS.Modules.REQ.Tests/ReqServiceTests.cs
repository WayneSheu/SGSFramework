using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Options;
using SGS.Modules.REQ.Application.Services;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Documents;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.ProjectContracts;
using Xunit;

namespace SGS.Modules.REQ.Tests;

/// <summary>固定回應的上游模型（不連網）。</summary>
internal sealed class StubChatClient(Func<IEnumerable<ChatMessage>, string> responder) : IChatClient
{
    public int Calls { get; private set; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, responder(messages))) { ModelId = "stub-model" });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

internal sealed class StubAiProvider(IChatClient client, bool enabled = true) : IAiChatClientProvider
{
    public bool IsEnabled => enabled;
    public string ModelName => "stub-model";
    public IChatClient GetChatClient() => client;
}

internal sealed class Fixture : IAsyncDisposable
{
    public Fixture(IChatClient? chat = null, bool aiEnabled = true, IMeetingProjectLookup? projects = null, IRequirementOpportunityLookup? opportunities = null)
    {
        Links = new ReqLinkService(projects ?? new NullMeetingProjectLookup(), opportunities ?? new NullRequirementOpportunityLookup());
        var opts = new DbContextOptionsBuilder<REQDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        Db = new REQDbContext(opts);
        Clock = TimeProvider.System;
        Audit = new ReqAuditWriter(Db, Clock);
        Options = Microsoft.Extensions.Options.Options.Create(new ReqOptions { ChunkChars = 2000 });
        Queue = new ReqAiQueue(Options);
        Chat = chat ?? new StubChatClient(_ => "{}");
        Ai = new StubAiProvider(Chat, aiEnabled);
        Files = new NullFileManagementService(NullLogger<NullFileManagementService>.Instance);
        Documents = new RequirementDocumentService(Db, Links, Audit, Clock);
        Jobs = new ReqAiJobService(Db, Audit, Queue, Ai, new NullMeetingTranscriptSource(), Files, new DocumentTextExtractor(), Options, Clock);
        Extraction = new RequirementExtractionService(Db, Audit, Queue, Ai, Scheduler, new NullMeetingTranscriptSource(), Files,
            new DocumentTextExtractor(), Options, Clock, NullLogger<RequirementExtractionService>.Instance);
    }

    public REQDbContext Db { get; }
    public ReqLinkService Links { get; }
    public TimeProvider Clock { get; }
    public ReqAuditWriter Audit { get; }
    public Microsoft.Extensions.Options.IOptions<ReqOptions> Options { get; }
    public ReqAiQueue Queue { get; }
    public IChatClient Chat { get; }
    public IAiChatClientProvider Ai { get; }
    public IFileManagementService Files { get; }
    public AiTaskScheduler Scheduler { get; } = new();
    public RequirementDocumentService Documents { get; }
    public ReqAiJobService Jobs { get; }
    public RequirementExtractionService Extraction { get; }

    public async ValueTask DisposeAsync()
    {
        Scheduler.Dispose();
        await Db.DisposeAsync();
    }
}

public sealed class RequirementDocumentServiceTests
{
    private static readonly ReqCaller Owner = new(Guid.NewGuid(), "alice", false, "t1");
    private static readonly ReqCaller Other = new(Guid.NewGuid(), "bob", false, "t2");
    private static readonly ReqCaller Admin = new(Guid.NewGuid(), "pmo", true, "t3");

    [Fact]
    public async Task Create_Assigns_Number_And_Audits_And_Hides_From_Others()
    {
        await using var f = new Fixture();
        var r = await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("LIMS 導入", "客戶 A", null, null, null));
        r.IsSuccess.Should().BeTrue();
        var doc = r.Value ?? throw new InvalidOperationException();
        doc.DocumentNo.Should().MatchRegex(@"^REQ-\d{4}-0001$");
        doc.Status.Should().Be(RequirementDocumentStatus.Draft);
        doc.SubmitBlockers.Should().NotBeEmpty();

        (await f.Documents.GetAsync(Other, doc.Id)).Error?.Status.Should().Be(404);
        (await f.Documents.GetAsync(Admin, doc.Id)).IsSuccess.Should().BeTrue();
        (await f.Documents.SearchAsync(Other, new DocumentSearchRequest())).TotalCount.Should().Be(0);
        (await f.Documents.SearchAsync(Owner, new DocumentSearchRequest { PageSize = 1000 })).PageSize.Should().Be(100);
        (await f.Db.AuditHistories.CountAsync(a => a.Action == RequirementAuditAction.Create)).Should().Be(1);
    }

    [Fact]
    public async Task Items_And_Clarifications_Flow()
    {
        await using var f = new Fixture();
        var doc = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("T", null, null, null, null))).Value ?? throw new InvalidOperationException();

        var withItem = (await f.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "報告產生", "產生 PDF 報告", 4, "manual"))).Value
            ?? throw new InvalidOperationException();
        var item = withItem.Items.Should().ContainSingle().Subject;
        item.ItemCode.Should().Be("FR-001");
        withItem.SubmitBlockers.Should().Contain(b => b.Contains("FR-001"));

        // 改分類 → 重新編號
        var moved = (await f.Documents.UpdateItemAsync(Owner, doc.Id, item.Id, new ItemInput(RequirementCategory.NFR, MoscowPriority.Must, "報告產生", "產生 PDF 報告", 4, null))).Value
            ?? throw new InvalidOperationException();
        moved.Items.Single().ItemCode.Should().Be("NFR-001");

        var options = new ScenarioOptions(new ScenarioOption("A", "a", null), new ScenarioOption("B", "b", "風險"), new ScenarioOption("C", "c", null));
        var withClar = (await f.Documents.AddClarificationAsync(Owner, doc.Id, new ClarificationInput(item.Id, "item", "範圍？", options, "以最小範圍報價"))).Value
            ?? throw new InvalidOperationException();
        var clar = withClar.Clarifications.Should().ContainSingle().Subject;
        clar.ItemCode.Should().Be("NFR-001");
        clar.Options.B.Risk.Should().Be("風險");

        var answered = (await f.Documents.AnswerClarificationAsync(Owner, doc.Id, clar.Id, new AnswerClarificationRequest("c", "客戶選 C", NewAmbiguityScore: 1))).Value
            ?? throw new InvalidOperationException();
        answered.Clarifications.Single().ResolutionStatus.Should().Be(ClarificationStatus.Answered);
        answered.Items.Single().AmbiguityScore.Should().Be(1);

        // 他人不可編輯
        (await f.Documents.AddItemAsync(Other, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "x", "y", 1, null))).Error?.Status.Should().Be(404);

        // 刪條目連帶刪除其澄清題
        var deleted = (await f.Documents.DeleteItemAsync(Owner, doc.Id, item.Id)).Value ?? throw new InvalidOperationException();
        deleted.Items.Should().BeEmpty();
        deleted.Clarifications.Should().BeEmpty();
    }

    [Fact]
    public async Task Validation_Errors_Are_400()
    {
        await using var f = new Fixture();
        (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest(" ", null, null, null, null))).Error?.Status.Should().Be(400);
        var doc = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("T", null, null, null, null))).Value ?? throw new InvalidOperationException();
        (await f.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "t", "d", 9, null))).Error?.Status.Should().Be(400);
        (await f.Documents.UpdateAsync(Owner, doc.Id, new UpdateDocumentRequest("bad", "T", null, null, null, new(), null))).Error?.Status.Should().Be(400);
    }
}

public sealed class RequirementExtractionTests
{
    private static readonly ReqCaller Owner = new(Guid.NewGuid(), "alice", false, "t1");

    private const string Source = "客戶希望系統自動產生檢驗報告 PDF。\n系統必須部署在客戶機房，不能連外網。\n\n報告須保存十年。";

    private const string ModelJson = """
        {
          "summary": "地端部署的檢驗報告系統",
          "dimensions": {
            "deployment_env": { "values": ["on_premise"], "state": "CONFIRMED", "source_ref": "txt2" },
            "execution_mode": { "values": [], "state": "AMBIGUOUS", "source_ref": "txt1", "note": "未說明即時或批次" }
          },
          "items": [
            { "category": "FR", "moscow": "Must", "title": "自動產生檢驗報告 PDF", "description": "系統依檢驗結果產生 PDF", "ambiguity_score": 2, "source_ref": "txt1" },
            { "category": "NFR", "moscow": "Must", "title": "報告保存十年", "description": "報告保存期限十年", "ambiguity_score": 3, "source_ref": "txt3" },
            { "category": "FR", "moscow": "Should", "title": "LINE 推播", "description": "原文沒有的需求", "ambiguity_score": 1, "source_ref": "seg42" }
          ],
          "clarifications": []
        }
        """;

    [Fact]
    public async Task Pasted_Text_Extraction_Writes_Draft_And_Rejects_Hallucinations()
    {
        var chat = new StubChatClient(_ => "```json\n" + ModelJson + "\n```");
        await using var f = new Fixture(chat);
        var doc = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("報告系統", null, null, null, null))).Value ?? throw new InvalidOperationException();

        var start = await f.Jobs.StartExtractionAsync(Owner, doc.Id, new ExtractionRequest(null, null, Source), "key-1");
        start.IsSuccess.Should().BeTrue();
        var job = start.Value ?? throw new InvalidOperationException();
        job.Status.Should().Be(AiJobStatus.Queued);
        (await f.Documents.GetAsync(Owner, doc.Id)).Value?.Status.Should().Be(RequirementDocumentStatus.AiDrafting);

        // 冪等：同 Key 回傳同一作業，不重複排入
        (await f.Jobs.StartExtractionAsync(Owner, doc.Id, new ExtractionRequest(null, null, Source), "key-1")).Value?.Id.Should().Be(job.Id);
        // AI 進行中禁止編輯
        (await f.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.FR, MoscowPriority.Must, "x", "y", 1, null))).Error?.Code.Should().Be("REQ.AI_RUNNING");

        f.Queue.Reader.TryRead(out var queued).Should().BeTrue();
        queued.Should().Be(job.Id);
        f.Queue.Reader.TryRead(out _).Should().BeFalse();
        await f.Extraction.RunAsync(queued, CancellationToken.None);
        f.Db.ChangeTracker.Clear();

        var done = (await f.Jobs.GetJobAsync(Owner, job.Id)).Value ?? throw new InvalidOperationException();
        done.Status.Should().Be(AiJobStatus.Succeeded);
        done.ResultSummary.Should().Contain("剔除 1 筆");

        var result = (await f.Documents.GetAsync(Owner, doc.Id)).Value ?? throw new InvalidOperationException();
        result.Status.Should().Be(RequirementDocumentStatus.Draft);
        result.Items.Select(i => i.ItemCode).Should().BeEquivalentTo(["FR-001", "NFR-001"]);
        result.Items.Should().OnlyContain(i => i.IsAiGenerated);
        result.Items.Should().NotContain(i => i.Title.Contains("LINE"));
        result.Dimensions.DeploymentEnv.Values.Should().Equal("on_premise");
        result.DeploymentMode.Should().Be("on_premise");
        result.Summary.Should().Be("地端部署的檢驗報告系統");
        // 模糊度 3 的 NFR 一定有澄清題；未確認的五個維度也各有一題
        result.Clarifications.Should().ContainSingle(c => c.ItemCode == "NFR-001");
        result.Clarifications.Count(c => c.TargetDimension != "item").Should().Be(5);
        (await f.Db.AuditHistories.CountAsync(a => a.Action == RequirementAuditAction.AiDraft)).Should().Be(2);
    }

    [Fact]
    public async Task Invalid_Model_Output_Falls_Back_To_Manual()
    {
        await using var f = new Fixture(new StubChatClient(_ => "抱歉，我無法處理。"));
        var doc = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("T", null, null, null, null))).Value ?? throw new InvalidOperationException();
        var job = (await f.Jobs.StartExtractionAsync(Owner, doc.Id, new ExtractionRequest(null, null, Source), null)).Value ?? throw new InvalidOperationException();
        await f.Extraction.RunAsync(job.Id, CancellationToken.None);
        f.Db.ChangeTracker.Clear();

        (await f.Jobs.GetJobAsync(Owner, job.Id)).Value?.Status.Should().Be(AiJobStatus.Fallback);
        var after = (await f.Documents.GetAsync(Owner, doc.Id)).Value ?? throw new InvalidOperationException();
        after.Status.Should().Be(RequirementDocumentStatus.Draft);
        after.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Start_Rejects_When_Disabled_Or_Ambiguous_Source()
    {
        await using var disabled = new Fixture(aiEnabled: false);
        var d1 = (await disabled.Documents.CreateAsync(Owner, new CreateDocumentRequest("T", null, null, null, null))).Value ?? throw new InvalidOperationException();
        (await disabled.Jobs.StartExtractionAsync(Owner, d1.Id, new ExtractionRequest(null, null, Source), null)).Error?.Status.Should().Be(503);

        await using var f = new Fixture();
        var d2 = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("T", null, null, null, null))).Value ?? throw new InvalidOperationException();
        (await f.Jobs.StartExtractionAsync(Owner, d2.Id, new ExtractionRequest(Guid.NewGuid(), null, Source), null)).Error?.Status.Should().Be(400);
        (await f.Jobs.StartExtractionAsync(Owner, d2.Id, new ExtractionRequest(null, null, null), null)).Error?.Status.Should().Be(400);
        (await f.Jobs.StartExtractionAsync(Owner, d2.Id, new ExtractionRequest(Guid.NewGuid(), null, null), null)).Error?.Status.Should().Be(503, "MTG 未安裝");
    }

    [Fact]
    public async Task Rerun_Replaces_Only_Untouched_Ai_Items()
    {
        var chat = new StubChatClient(_ => ModelJson);
        await using var f = new Fixture(chat);
        var doc = (await f.Documents.CreateAsync(Owner, new CreateDocumentRequest("T", null, null, null, null))).Value ?? throw new InvalidOperationException();
        var j1 = (await f.Jobs.StartExtractionAsync(Owner, doc.Id, new ExtractionRequest(null, null, Source), null)).Value ?? throw new InvalidOperationException();
        await f.Extraction.RunAsync(j1.Id, CancellationToken.None);
        f.Db.ChangeTracker.Clear();

        var first = (await f.Documents.GetAsync(Owner, doc.Id)).Value ?? throw new InvalidOperationException();
        var fr = first.Items.Single(i => i.ItemCode == "FR-001");
        await f.Documents.UpdateItemAsync(Owner, doc.Id, fr.Id, new ItemInput(fr.Category, fr.MoscowPriority, "人工修改", fr.Description, 1, fr.SourceRef));
        await f.Documents.AddItemAsync(Owner, doc.Id, new ItemInput(RequirementCategory.Constraint, MoscowPriority.Must, "預算上限", "200 萬", 1, "manual"));
        f.Db.ChangeTracker.Clear();

        var j2 = (await f.Jobs.StartExtractionAsync(Owner, doc.Id, new ExtractionRequest(null, null, Source), null)).Value ?? throw new InvalidOperationException();
        await f.Extraction.RunAsync(j2.Id, CancellationToken.None);
        f.Db.ChangeTracker.Clear();

        var second = (await f.Documents.GetAsync(Owner, doc.Id)).Value ?? throw new InvalidOperationException();
        second.Items.Should().Contain(i => i.Title == "人工修改" && i.ItemCode == "FR-001");
        second.Items.Should().Contain(i => i.Title == "預算上限");
        // 未修改的 AI 條目被替換（草稿階段編號可重用；凍結後才是不可變的條款編號）
        var oldNfr = first.Items.Single(i => i.ItemCode == "NFR-001");
        second.Items.Should().ContainSingle(i => i.Category == RequirementCategory.NFR).Which.Id.Should().NotBe(oldNfr.Id);
        chat.Calls.Should().Be(2);
    }
}
