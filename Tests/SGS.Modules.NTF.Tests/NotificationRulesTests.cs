using FluentAssertions;
using SGS.Modules.NTF.Application.Rules;

namespace SGS.Modules.NTF.Tests;

public sealed class NotificationRulesTests
{
    [Fact]
    public void Truncate_短於上限_原樣回傳並去除前後空白()
    {
        NotificationRules.Truncate("  合約到期  ", 10).Should().Be("合約到期");
    }

    [Fact]
    public void Truncate_超過上限_截斷並以省略號結尾且長度等於上限()
    {
        var result = NotificationRules.Truncate(new string('a', 50), 10);
        result.Should().HaveLength(10).And.EndWith("…");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void TruncateOrNull_空白_回傳Null(string? value)
    {
        NotificationRules.TruncateOrNull(value, 10).Should().BeNull();
    }

    [Theory]
    [InlineData("/sgs.modules.pms/contracts/1", "/sgs.modules.pms/contracts/1")]
    [InlineData("  /notifications  ", "/notifications")]
    public void NormalizeUrl_站內相對路徑_接受(string input, string expected)
    {
        NotificationRules.NormalizeUrl(input, 500).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("relative/path")]
    [InlineData("/a\nb")]
    public void NormalizeUrl_外部或可疑路徑_拒絕(string input)
    {
        NotificationRules.NormalizeUrl(input, 500).Should().BeNull();
    }

    [Fact]
    public void NormalizeUrl_超過長度_拒絕而非截斷()
    {
        NotificationRules.NormalizeUrl("/" + new string('a', 600), 500).Should().BeNull();
    }

    [Theory]
    [InlineData(null, "system")]
    [InlineData(" Approval ", "approval")]
    public void NormalizeCategory_小寫且預設System(string? input, string expected)
    {
        NotificationRules.NormalizeCategory(input, 32).Should().Be(expected);
    }

    [Fact]
    public void MergeRecipients_跨來源去重_忽略大小寫與空白並保留順序()
    {
        var result = NotificationRules.MergeRecipients(
            ["A1", " b2 ", null, ""],
            ["a1", "C3", "B2"]);

        result.Should().Equal("A1", "b2", "C3");
    }

    [Fact]
    public void CleanupCutoffs_依保留天數計算已讀與未讀截止時間()
    {
        var now = new DateTimeOffset(2026, 12, 1, 3, 40, 0, TimeSpan.Zero);

        var (read, unread) = NotificationRules.CleanupCutoffs(now, 90, 365);

        read.Should().Be(now.AddDays(-90));
        unread.Should().Be(now.AddDays(-365));
    }

    [Fact]
    public void CleanupCutoffs_保留天數小於1_拋出例外()
    {
        var act = () => NotificationRules.CleanupCutoffs(DateTimeOffset.UnixEpoch, 0, 365);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void EndpointHash_固定64字元小寫Hex且相同端點結果一致()
    {
        const string endpoint = "https://fcm.googleapis.com/fcm/send/abc123";

        var hash = NotificationRules.EndpointHash(endpoint);

        hash.Should().HaveLength(64).And.MatchRegex("^[0-9a-f]+$");
        NotificationRules.EndpointHash("  " + endpoint + " ").Should().Be(hash);
        NotificationRules.EndpointHash(endpoint + "x").Should().NotBe(hash);
    }

    [Theory]
    [InlineData(0, "Info")]
    [InlineData(1, "Warning")]
    [InlineData(2, "Critical")]
    [InlineData(99, "Info")]
    public void SeverityName_對應名稱且未知值視為Info(int severity, string expected)
    {
        NotificationRules.SeverityName(severity).Should().Be(expected);
    }
}
