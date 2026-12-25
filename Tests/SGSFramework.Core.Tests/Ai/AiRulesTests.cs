using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Security.Cryptography;
using FluentAssertions;
using Polly.Timeout;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Ai.Pipeline;
using Xunit;

namespace SGSFramework.Core.Tests.Ai;

public class PiiMaskingRulesTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    [Theory]
    [InlineData("A123456789", true)]
    [InlineData("a123456789", true)]
    [InlineData("A123456788", false)] // 檢核碼錯誤
    [InlineData("A323456789", false)] // 第二碼不合法
    [InlineData("A12345678", false)]
    public void 身分證檢核碼(string id, bool expected) => PiiMaskingRules.IsValidTaiwanId(id).Should().Be(expected);

    [Theory]
    [InlineData("4111111111111111", true)]
    [InlineData("5500000000000004", true)]
    [InlineData("4111111111111112", false)]
    public void Luhn檢核(string digits, bool expected) => PiiMaskingRules.PassesLuhn(digits).Should().Be(expected);

    [Fact]
    public void 有效身分證遮罩_無效檢核碼保留()
    {
        var r = PiiMaskingRules.Mask("客戶 A123456789，另一筆 A123456788", Key);
        r.Text.Should().NotContain("A123456789").And.Contain("[TWID#").And.Contain("A123456788");
        r.Counts[PiiMaskingRules.TaiwanId].Should().Be(1);
    }

    [Fact]
    public void 信用卡須通過Luhn才遮罩()
    {
        var r = PiiMaskingRules.Mask("卡號 4111-1111-1111-1111；預算 4111111111111112 元", Key);
        r.Text.Should().NotContain("4111-1111-1111-1111").And.Contain("[CARD#").And.Contain("4111111111111112");
    }

    [Fact]
    public void 手機_Email_連線字串_金鑰皆遮罩()
    {
        const string input = "聯絡 0912-345-678 或 +886 912345678、pm@example.com；Server=db;User Id=sa;Password=P@ss w0rd;api_key=abcd1234efgh5678ijkl；Authorization: Bearer abcdefghijklmnopqrstuvwxyz";
        var r = PiiMaskingRules.Mask(input, Key);

        r.Text.Should().NotContain("0912-345-678").And.NotContain("912345678").And.NotContain("pm@example.com")
            .And.NotContain("P@ss").And.NotContain("abcd1234efgh5678ijkl").And.NotContain("abcdefghijklmnopqrstuvwxyz");
        r.Text.Should().Contain("Password=[SECRET#").And.Contain("Server=db");
        r.Counts[PiiMaskingRules.Mobile].Should().Be(2);
    }

    [Fact]
    public void 同值同佔位符_不同金鑰不同佔位符()
    {
        var a = PiiMaskingRules.Mask("0912345678 與 0912-345-678", Key).Text;
        var placeholders = System.Text.RegularExpressions.Regex.Matches(a, @"\[PHONE#[0-9a-f]{8}\]").Select(m => m.Value).ToList();
        placeholders.Should().HaveCount(2);
        placeholders[0].Should().Be(placeholders[1], "同一支手機在同一行程內須對應同一佔位符");

        var other = PiiMaskingRules.Mask("0912345678", RandomNumberGenerator.GetBytes(32)).Text;
        other.Should().NotBe(placeholders[0]);
    }

    [Fact]
    public void 一般需求文字不受影響()
    {
        const string text = "系統須支援 100 位使用者同時上線，檢驗報告保存 10 年，訂單編號 2026120100001。";
        PiiMaskingRules.Mask(text, Key).Text.Should().Be(text);
    }

    [Fact]
    public void 金鑰長度不足拒絕() =>
        FluentActions.Invoking(() => PiiMaskingRules.Mask("x", new byte[8])).Should().Throw<ArgumentException>();
}

public class InternalUrlAndReasoningRulesTests
{
    [Theory]
    [InlineData("http://localhost:1234/v1", true)]
    [InlineData("http://127.0.0.1:11434", true)]
    [InlineData("http://192.168.1.20:8080", true)]
    [InlineData("http://ollama-host:11434", true)]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("http://8.8.8.8", false)]
    [InlineData("http://user:pw@localhost", false)]
    [InlineData("ftp://localhost", false)]
    [InlineData(null, false)]
    public void 內網白名單(string? url, bool expected) => InternalUrlRules.IsAllowed(url).Should().Be(expected);

    [Fact]
    public void 移除思考區塊() =>
        ReasoningRules.StripReasoning("<think>想一下</think>\n答案").Should().Be("答案");

    [Fact]
    public void 未結束思考區塊整段丟棄() =>
        ReasoningRules.StripReasoning("前言<think>被截斷").Should().Be("前言");

    [Fact]
    public void NoThink不重複附加() =>
        ReasoningRules.AppendNoThink(ReasoningRules.AppendNoThink("問題")).Should().Be("問題\n/no_think");

    [Theory]
    [InlineData("```json\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("以下是結果：{\"a\":{\"b\":2}} 謝謝", "{\"a\":{\"b\":2}}")]
    [InlineData("<think>x</think>[1,2]", "[1,2]")]
    public void 擷取JSON(string raw, string expected) => ReasoningRules.ExtractJson(raw).Should().Be(expected);

    [Theory]
    [InlineData("http://localhost:1234", "http://localhost:1234/v1/")]
    [InlineData("http://localhost:1234/v1/", "http://localhost:1234/v1/")]
    public void OpenAI端點補v1(string baseUrl, string expected) =>
        ReasoningRules.BuildOpenAiEndpoint(baseUrl).ToString().Should().Be(expected);
}

public class ResilienceTransientTests
{
    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.GatewayTimeout, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    public void Http狀態碼判斷(HttpStatusCode status, bool expected) =>
        ResilienceChatClient.IsTransient(new HttpRequestException("x", null, status)).Should().Be(expected);

    [Fact]
    public void 連線中斷與單次逾時可重試()
    {
        ResilienceChatClient.IsTransient(new HttpRequestException("連線失敗")).Should().BeTrue();
        ResilienceChatClient.IsTransient(new TimeoutRejectedException()).Should().BeTrue();
        ResilienceChatClient.IsTransient(new InvalidOperationException()).Should().BeFalse();
    }

    [Theory]
    [InlineData(429, true)]
    [InlineData(503, true)]
    [InlineData(400, false)]
    [InlineData(401, false)]
    public void OpenAI例外狀態碼判斷(int status, bool expected) =>
        ResilienceChatClient.IsTransient(new ClientResultException("x", new StubResponse(status))).Should().Be(expected);

    private sealed class StubResponse(int status) : PipelineResponse
    {
        public override int Status => status;
        public override string ReasonPhrase => string.Empty;
        public override Stream? ContentStream { get; set; }
        public override BinaryData Content => BinaryData.Empty;
        protected override PipelineResponseHeaders HeadersCore => throw new NotSupportedException();
        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => BinaryData.Empty;
        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(BinaryData.Empty);
        public override void Dispose() { }
    }
}
