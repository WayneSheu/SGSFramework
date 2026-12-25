using System.Net;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGSFramework.Core.Ai;
using Xunit;

namespace SGSFramework.Core.Tests.Ai;

/// <summary>整條管線（遙測 → 遮罩 → 韌性 → 推理控制）以 Keyed Stub 取代上游驗證。</summary>
public class AiPipelineTests
{
    private sealed class StubUpstream : IChatClient
    {
        public List<List<ChatMessage>> Calls { get; } = [];
        public Queue<Func<ChatResponse>> Responses { get; } = new();

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            var next = Responses.Count > 0 ? Responses.Dequeue() : () => new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
            return Task.FromResult(next());
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private static (IAiChatClientProvider Provider, StubUpstream Stub) Build(Dictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["AiGateway:Enabled"] = "true",
            ["AiGateway:BaseUrl"] = "http://localhost:1234/v1",
            ["AiGateway:Model"] = "test-model",
            ["AiGateway:RetryBaseDelaySeconds"] = "0.1",
            ["AiGateway:MaxRetries"] = "2"
        };
        foreach (var (k, v) in overrides ?? []) settings[k] = v;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var stub = new StubUpstream();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        // 先註冊 Stub：AddSGSFrameworkAi 以 TryAdd 註冊上游，不會覆蓋（整合測試亦可 RemoveAllKeyed 後重註）
        services.AddKeyedSingleton<IChatClient>(AiServiceKeys.UpstreamRawChatClient, stub);
        services.AddSGSFrameworkAi();
        var sp = services.BuildServiceProvider();
        return (sp.GetRequiredService<IAiChatClientProvider>(), stub);
    }

    [Fact]
    public async Task 送出前遮罩並附加NoThink_回應移除思考()
    {
        var (provider, stub) = Build();
        stub.Responses.Enqueue(() => new ChatResponse(new ChatMessage(ChatRole.Assistant, "<think>內部推理</think>結論")));

        var response = await provider.GetChatClient().GetResponseAsync("客戶電話 0912-345-678，身分證 A123456789");

        var sent = stub.Calls.Single().Single().Text;
        sent.Should().NotContain("0912-345-678").And.NotContain("A123456789").And.EndWith("/no_think");
        response.Text.Should().Be("結論");
    }

    [Fact]
    public async Task 關閉遮罩與推理控制時原文送出()
    {
        var (provider, stub) = Build(new() { ["AiGateway:MaskPii"] = "false", ["AiGateway:DisableReasoning"] = "false" });
        await provider.GetChatClient().GetResponseAsync("0912-345-678");
        stub.Calls.Single().Single().Text.Should().Be("0912-345-678");
    }

    [Fact]
    public async Task 暫時性錯誤重試後成功()
    {
        var (provider, stub) = Build();
        stub.Responses.Enqueue(() => throw new HttpRequestException("busy", null, HttpStatusCode.ServiceUnavailable));
        stub.Responses.Enqueue(() => new ChatResponse(new ChatMessage(ChatRole.Assistant, "第二次成功")));

        var response = await provider.GetChatClient().GetResponseAsync("問題");

        response.Text.Should().Be("第二次成功");
        stub.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task 用戶端錯誤快速失敗不重試()
    {
        var (provider, stub) = Build();
        stub.Responses.Enqueue(() => throw new HttpRequestException("bad", null, HttpStatusCode.BadRequest));

        await FluentActions.Awaiting(() => provider.GetChatClient().GetResponseAsync("問題")).Should().ThrowAsync<HttpRequestException>();
        stub.Calls.Should().HaveCount(1);
    }

    [Fact]
    public async Task 重試用盡後拋出()
    {
        var (provider, stub) = Build();
        for (var i = 0; i < 3; i++) stub.Responses.Enqueue(() => throw new HttpRequestException("busy", null, HttpStatusCode.TooManyRequests));

        await FluentActions.Awaiting(() => provider.GetChatClient().GetResponseAsync("問題")).Should().ThrowAsync<HttpRequestException>();
        stub.Calls.Should().HaveCount(3, "1 次原始呼叫 + 2 次重試");
    }

    public sealed record Answer(string Name, int Score);

    [Fact]
    public async Task 結構化輸出_容忍Markdown圍欄()
    {
        var (provider, stub) = Build();
        stub.Responses.Enqueue(() => new ChatResponse(new ChatMessage(ChatRole.Assistant, "好的：\n```json\n{\"name\":\"需求\",\"score\":3}\n```")));

        var result = await provider.GetChatClient().GetStructuredAsync<Answer>([new ChatMessage(ChatRole.User, "x")]);

        result.Succeeded.Should().BeTrue();
        result.Value.Should().Be(new Answer("需求", 3));
    }

    [Fact]
    public async Task 結構化輸出_非JSON回報錯誤()
    {
        var (provider, stub) = Build();
        stub.Responses.Enqueue(() => new ChatResponse(new ChatMessage(ChatRole.Assistant, "我無法回答")));

        var result = await provider.GetChatClient().GetStructuredAsync<Answer>([new ChatMessage(ChatRole.User, "x")]);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void 未啟用時上游拒絕呼叫()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AiGateway:Enabled"] = "false" }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddSGSFrameworkAi();
        var provider = services.BuildServiceProvider().GetRequiredService<IAiChatClientProvider>();

        provider.IsEnabled.Should().BeFalse();
        FluentActions.Awaiting(() => provider.GetChatClient().GetResponseAsync("x")).Should().ThrowAsync<AiGatewayException>();
    }

    [Fact]
    public void 啟用但位址非內網_啟動驗證失敗()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AiGateway:Enabled"] = "true",
            ["AiGateway:BaseUrl"] = "https://api.openai.com/v1"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddSGSFrameworkAi();
        var sp = services.BuildServiceProvider();

        FluentActions.Invoking(() => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiGatewayOptions>>().Value)
            .Should().Throw<Microsoft.Extensions.Options.OptionsValidationException>();
    }
}
