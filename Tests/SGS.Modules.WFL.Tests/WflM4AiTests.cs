using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Extensions;
using SGS.Modules.WFL.Application.Services;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.UserNotifications;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.WFL.Tests;

/// <summary>M4-3：AI 初審節點的純函式行為</summary>
public sealed class WflM4AiEngineTests
{
    internal static WorkflowModel AiModel(int timeout = 30, int threshold = 70, params string[] inputs) => new()
    {
        Nodes =
        [
            new WorkflowNode { Id = "start", Type = NodeType.Start, Next = "ai" },
            new WorkflowNode { Id = "ai", Type = NodeType.AiReview, Name = "AI 初審", AiTimeoutSeconds = timeout, AiHighRiskThreshold = threshold, AiInputVariables = inputs, ActionArgument = "檢查金額合理性", Next = "s1" },
            new WorkflowNode
            {
                Id = "s1", Type = NodeType.Approval, Name = "簽核", Approvers = [new ApproverSpec { Type = ApproverKind.Variable, Value = "approvers" }],
                OnApproved = "ok", OnRejected = "no"
            },
            new WorkflowNode { Id = "ok", Type = NodeType.End, Outcome = ProcessStatus.Approved },
            new WorkflowNode { Id = "no", Type = NodeType.End, Outcome = ProcessStatus.Rejected }
        ]
    };

    [Fact]
    public void Navigator_Stops_At_AiReview_As_SystemNode() =>
        WorkflowNavigator.FromStart(AiModel(), new JsonObject()).SystemNode!.Id.Should().Be("ai");

    [Fact]
    public void Validator_Accepts_Valid_AiReview() => WorkflowDefinitionValidator.Validate(AiModel(30, 70, "amount", "reason")).Should().BeEmpty();

    [Theory]
    [InlineData(1, 70)]
    [InlineData(301, 70)]
    [InlineData(30, 0)]
    [InlineData(30, 101)]
    public void Validator_Rejects_Out_Of_Range(int timeout, int threshold) =>
        WorkflowDefinitionValidator.Validate(AiModel(timeout, threshold)).Should().NotBeEmpty();

    [Fact]
    public void Validator_Rejects_Bad_Input_Variable_Name() =>
        WorkflowDefinitionValidator.Validate(AiModel(30, 70, "bad name")).Should().Contain(e => e.Contains("輸入變數"));
}

/// <summary>M4-3：AI 初審節點的非同步執行、降級與續行</summary>
public sealed class WflM4AiServiceTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private AsyncServiceScope _scope;
    private readonly FakeDirectory _directory = new();
    private readonly StubReviewer _reviewer = new();
    private bool _withReviewer = true;

    private IServiceProvider Sp => _scope.ServiceProvider;
    private WFLDbContext Db => Sp.GetRequiredService<WFLDbContext>();

    private sealed class StubReviewer : IWorkflowAiReviewer
    {
        public Func<WorkflowAiReviewRequest, CancellationToken, Task<WorkflowAiReviewResult>> Impl { get; set; } =
            (_, _) => Task.FromResult(WorkflowAiReviewResult.Ok(80, "金額偏高", ["金額超過歷史均值"]));
        public WorkflowAiReviewRequest? Seen { get; private set; }

        public Task<WorkflowAiReviewResult> ReviewAsync(WorkflowAiReviewRequest request, CancellationToken cancellationToken = default)
        {
            Seen = request;
            return Impl(request, cancellationToken);
        }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    private void Build(bool withReviewer = true, int maxRetries = 10)
    {
        _withReviewer = withReviewer;
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<WFLDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddLogging();
        services.AddModuleWflApplication(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Wfl:OutboxMaxRetries"] = maxRetries.ToString() }).Build());
        services.AddSingleton<IUserDirectory>(_directory);
        services.AddSingleton<IOrgHierarchyReader>(new FakeOrg());
        services.AddSingleton<SGSFramework.Core.Calendars.IWorkCalendarProvider, SGSFramework.Core.Calendars.NullWorkCalendarProvider>();
        services.AddSingleton(Substitute.For<IUserNotificationPublisher>());
        if (_withReviewer) services.AddSingleton<IWorkflowAiReviewer>(_reviewer);
        _root = services.BuildServiceProvider();
        _scope = _root.CreateAsyncScope();
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        if (_root is not null) await _root.DisposeAsync();
    }

    private async Task<WorkflowStartResult> StartAsync(WorkflowModel? model = null)
    {
        (await Sp.GetRequiredService<WorkflowDefinitionService>().SeedPublishedAsync("tst.ai", "tst.ai", "TST", "測試", model ?? WflM4AiEngineTests.AiModel(30, 70, "amount"), default)).Should().BeTrue();
        return await Sp.GetRequiredService<IWorkflowLauncher>().StartAsync(new WorkflowStartRequest
        {
            DefinitionKey = "tst.ai", BusinessModule = "TST", BusinessKey = "B-1", Title = "AI 測試", InitiatorUserId = "applicant",
            Variables = new Dictionary<string, object?>
            {
                ["approvers"] = new[] { "m1" }, ["amount"] = 1234, ["secret"] = "do-not-send", ["reviewContext"] = "已遮罩的說明"
            }
        });
    }

    private async Task<JsonObject> VarsAsync() =>
        JsonNode.Parse((await Db.Processes.AsNoTracking().SingleAsync()).VariablesJson)!.AsObject();

    [Fact]
    public async Task Start_Pauses_At_AiNode_Without_Calling_Model_Or_Creating_Tasks()
    {
        Build();
        (await StartAsync()).Started.Should().BeTrue();

        _reviewer.Seen.Should().BeNull("模型呼叫在 Outbox 非同步執行，不在起單交易內");
        var process = await Db.Processes.AsNoTracking().SingleAsync();
        process.Status.Should().Be(ProcessStatus.Running);
        process.CurrentNodeId.Should().Be("ai");
        (await Db.Tasks.AnyAsync()).Should().BeFalse();
        (await Db.OutboxMessages.AsNoTracking().CountAsync(m => m.Type == WorkflowRuntime.AiReviewEventType)).Should().Be(1);
    }

    [Fact]
    public async Task Success_Writes_Variables_Then_Reaches_Approval_Sending_Only_Whitelisted_Inputs()
    {
        Build();
        (await StartAsync()).Started.Should().BeTrue();
        (await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default)).Should().Be(1);

        _reviewer.Seen!.Inputs.Keys.Should().BeEquivalentTo("amount");
        _reviewer.Seen.Context.Should().Be("已遮罩的說明");
        _reviewer.Seen.Instruction.Should().Be("檢查金額合理性");

        var vars = await VarsAsync();
        vars["aiStatus"]!.GetValue<string>().Should().Be("Done");
        vars["aiRiskScore"]!.GetValue<int>().Should().Be(80);
        vars["aiRiskLevel"]!.GetValue<string>().Should().Be("High");
        (await Db.Processes.AsNoTracking().SingleAsync()).CurrentNodeId.Should().Be("s1");
        (await Db.Tasks.AsNoTracking().SingleAsync()).AssigneeUserId.Should().Be("m1");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.AiReviewDone)).Should().BeTrue();
        (await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Type == WorkflowRuntime.AiReviewEventType)).ProcessedOnUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task Model_Reports_Failure_Falls_Back_To_Human()
    {
        Build();
        _reviewer.Impl = (_, _) => Task.FromResult(WorkflowAiReviewResult.Fail("輸出無法解析"));
        (await StartAsync()).Started.Should().BeTrue();
        await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default);

        var vars = await VarsAsync();
        vars["aiStatus"]!.GetValue<string>().Should().Be("Fallback");
        vars["aiRiskLevel"]!.GetValue<string>().Should().Be("Unknown");
        (await Db.Tasks.AsNoTracking().SingleAsync()).AssigneeUserId.Should().Be("m1");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.EventType == TimelineEvents.Warning && t.Comment!.Contains("降級"))).Should().BeTrue();
    }

    [Fact]
    public async Task Model_Exception_Falls_Back_Without_Retrying()
    {
        Build();
        _reviewer.Impl = (_, _) => throw new InvalidOperationException("boom");
        (await StartAsync()).Started.Should().BeTrue();
        await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default);

        (await VarsAsync())["aiStatus"]!.GetValue<string>().Should().Be("Fallback");
        (await Db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Type == WorkflowRuntime.AiReviewEventType)).RetryCount.Should().Be(0);
    }

    [Fact]
    public async Task Model_Timeout_Falls_Back()
    {
        Build();
        _reviewer.Impl = async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return WorkflowAiReviewResult.Ok(10, "x");
        };
        // 節點逾時最小值 5 秒；直接改訊息內容為 1 秒以縮短測試
        (await StartAsync()).Started.Should().BeTrue();
        var message = await Db.OutboxMessages.SingleAsync(m => m.Type == WorkflowRuntime.AiReviewEventType);
        message.Content = message.Content.Replace("\"timeoutSeconds\":30", "\"timeoutSeconds\":1");
        await Db.SaveChangesAsync();

        await Sp.GetRequiredService<WorkflowOutboxDispatcher>().DispatchPendingAsync(default);
        (await VarsAsync())["aiStatus"]!.GetValue<string>().Should().Be("Fallback");
        (await Db.Timeline.AsNoTracking().AnyAsync(t => t.Comment!.Contains("未回應"))).Should().BeTrue();
    }

    [Fact]
    public async Task No_Reviewer_Installed_Degrades_Immediately_At_Start()
    {
        Build(withReviewer: false);
        (await StartAsync()).Started.Should().BeTrue();

        (await Db.OutboxMessages.AnyAsync(m => m.Type == WorkflowRuntime.AiReviewEventType)).Should().BeFalse();
        (await VarsAsync())["aiStatus"]!.GetValue<string>().Should().Be("Fallback");
        (await Db.Processes.AsNoTracking().SingleAsync()).CurrentNodeId.Should().Be("s1");
    }

    [Fact]
    public async Task Resume_Is_Idempotent_And_Ignored_After_Process_Closed()
    {
        Build();
        (await StartAsync()).Started.Should().BeTrue();
        var processId = (await Db.Processes.AsNoTracking().SingleAsync()).Id;
        var service = Sp.GetRequiredService<WorkflowAiReviewService>();

        (await service.ResumeAsync(processId, "ai", WorkflowAiReviewResult.Ok(10, "ok"), null, default)).Should().BeNull();
        (await service.ResumeAsync(processId, "ai", WorkflowAiReviewResult.Ok(10, "ok"), null, default)).Should().BeNull();
        (await Db.Tasks.AsNoTracking().CountAsync()).Should().Be(1, "重複續行不得重複建立待辦");

        var process = await Db.Processes.SingleAsync();
        process.Status = ProcessStatus.Withdrawn;
        process.CurrentNodeId = null;
        await Db.SaveChangesAsync();
        (await service.ResumeAsync(processId, "ai", WorkflowAiReviewResult.Ok(10, "ok"), null, default)).Should().BeNull();
    }
}
