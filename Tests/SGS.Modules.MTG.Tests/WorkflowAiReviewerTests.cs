using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SGS.Modules.MTG.Application.Services;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Workflows;
using Xunit;

namespace SGS.Modules.MTG.Tests;

public class WorkflowAiReviewerTests
{
    private sealed class FakeGenerator(Func<string, Task<string>> impl) : ITextGenerator
    {
        public string ModelName => "fake";
        public string? LastPrompt { get; private set; }
        public Task<string> GenerateAsync(string prompt, CancellationToken cancellationToken) { LastPrompt = prompt; return impl(prompt); }
    }

    private static WorkflowAiReviewRequest Req() =>
        new(Guid.NewGuid(), "TST", "B-1", "出差申請", "檢查金額", new Dictionary<string, object?> { ["amount"] = 1234 }, "說明");

    private static WorkflowAiReviewer Make(FakeGenerator g, AiComputeGate? gate = null) =>
        new(g, gate ?? new AiComputeGate(new SGSFramework.Core.Ai.BasicAiTaskScheduler()), NullLogger<WorkflowAiReviewer>.Instance);

    [Fact]
    public async Task Parses_Json_Wrapped_In_Noise_And_Clamps_Score()
    {
        var g = new FakeGenerator(_ => Task.FromResult("好的：\n{\"riskScore\":130,\"summary\":\"金額偏高\",\"findings\":[\"超額\",\" \"]}\n謝謝"));
        var r = await Make(g).ReviewAsync(Req());
        r.Success.Should().BeTrue();
        r.RiskScore.Should().Be(100);
        r.Summary.Should().Be("金額偏高");
        r.Findings.Should().Equal("超額");
    }

    [Theory]
    [InlineData("")]
    [InlineData("沒有 JSON")]
    [InlineData("{\"summary\":\"缺分數\"}")]
    [InlineData("{\"riskScore\":\"abc\"}")]
    [InlineData("{bad json}")]
    public async Task Unparseable_Output_Reports_Failure(string output)
    {
        var r = await Make(new FakeGenerator(_ => Task.FromResult(output))).ReviewAsync(Req());
        r.Success.Should().BeFalse();
    }

    [Fact]
    public async Task Generator_Exception_Reports_Failure_Not_Throw()
    {
        var r = await Make(new FakeGenerator(_ => throw new HttpRequestException("down"))).ReviewAsync(Req());
        r.Success.Should().BeFalse();
    }

    [Fact]
    public async Task Busy_Compute_Gate_Reports_Failure_Without_Calling_Model()
    {
        var gate = new AiComputeGate(new SGSFramework.Core.Ai.BasicAiTaskScheduler());
        await using var lease = await gate.EnterAsync(default);
        var g = new FakeGenerator(_ => Task.FromResult("{\"riskScore\":1}"));
        var r = await Make(g, gate).ReviewAsync(Req());
        r.Success.Should().BeFalse();
        g.LastPrompt.Should().BeNull();
    }

    [Fact]
    public async Task Gate_Is_Released_After_Review()
    {
        var gate = new AiComputeGate(new SGSFramework.Core.Ai.BasicAiTaskScheduler());
        await Make(new FakeGenerator(_ => Task.FromResult("{\"riskScore\":5}")), gate).ReviewAsync(Req());
        (await gate.TryEnterAsync(TimeSpan.Zero, default)).Should().NotBeNull();
    }

    [Fact]
    public async Task Prompt_Contains_Only_Provided_Fields()
    {
        var g = new FakeGenerator(_ => Task.FromResult("{\"riskScore\":5}"));
        await Make(g).ReviewAsync(Req());
        g.LastPrompt.Should().Contain("出差申請").And.Contain("amount").And.Contain("檢查金額");
    }
}

public class AiComputeGateSharedSchedulerTests
{
    [Fact]
    public async Task Gate_Shares_Core_Scheduler_With_Other_Modules()
    {
        var scheduler = new SGSFramework.Core.Ai.BasicAiTaskScheduler();
        var gate = new SGS.Modules.MTG.Application.Services.AiComputeGate(scheduler);

        // 其他模組（例如 REQ）佔用唯一的 GPU 槽：MTG 的初審必須降級
        await using (await scheduler.AcquireAsync(SGSFramework.Core.Ai.AiTaskPriority.Low))
        {
            (await gate.TryEnterAsync(TimeSpan.Zero, default)).Should().BeNull();
        }

        await using (var lease = await gate.TryEnterAsync(TimeSpan.Zero, default))
            lease.Should().NotBeNull();
        (await scheduler.TryAcquireAsync(TimeSpan.Zero)).Should().NotBeNull("歸還後槽位須歸還");
    }
}
