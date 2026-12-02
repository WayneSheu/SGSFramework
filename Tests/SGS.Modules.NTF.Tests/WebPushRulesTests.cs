using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using SGS.Modules.NTF.Application.Options;
using SGS.Modules.NTF.Application.WebPush;

namespace SGS.Modules.NTF.Tests;

public sealed class WebPushRulesTests
{
    private static readonly IReadOnlyList<string> Hosts = WebPushOptions.DefaultAllowedEndpointHosts;

    [Theory]
    [InlineData("fcm.googleapis.com", true)]
    [InlineData("updates.push.services.mozilla.com", true)]
    [InlineData("wns2-by3p.notify.windows.com", true)]
    [InlineData("web.push.apple.com", true)]
    [InlineData("FCM.GoogleApis.com", true)]
    [InlineData("evilfcm.googleapis.com.attacker.io", false)]
    [InlineData("notgoogleapis.com", false)]
    [InlineData("localhost", false)]
    [InlineData("10.0.0.5", false)]
    public void IsAllowedHost_後綴比對(string host, bool expected)
    {
        WebPushRules.IsAllowedHost(host, Hosts).Should().Be(expected);
    }

    [Fact]
    public void IsAllowedHost_允許值可帶星號前綴()
    {
        WebPushRules.IsAllowedHost("a.push.example.com", ["*.push.example.com"]).Should().BeTrue();
    }

    [Fact]
    public void ValidateSubscription_合法訂閱_回傳Null()
    {
        var (p256dh, auth) = NewClientKeys();
        WebPushRules.ValidateSubscription("https://fcm.googleapis.com/fcm/send/abc:123", p256dh, auth, Hosts).Should().BeNull();
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://intranet.local/api/admin")]
    [InlineData("https://user:pw@fcm.googleapis.com/x")]
    [InlineData("not-a-url")]
    [InlineData("")]
    public void ValidateSubscription_端點不合法_回傳錯誤(string endpoint)
    {
        var (p256dh, auth) = NewClientKeys();
        WebPushRules.ValidateSubscription(endpoint, p256dh, auth, Hosts).Should().NotBeNull();
    }

    [Fact]
    public void ValidateSubscription_公鑰不在曲線上_回傳錯誤()
    {
        var bad = new byte[65];
        bad[0] = 0x04;
        bad[1] = 1;
        var (_, auth) = NewClientKeys();
        WebPushRules.ValidateSubscription("https://fcm.googleapis.com/x", WebPushCrypto.Base64UrlEncode(bad), auth, Hosts)
            .Should().Contain("p256dh");
    }

    [Fact]
    public void ValidateSubscription_Auth長度錯誤_回傳錯誤()
    {
        var (p256dh, _) = NewClientKeys();
        WebPushRules.ValidateSubscription("https://fcm.googleapis.com/x", p256dh, WebPushCrypto.Base64UrlEncode(new byte[8]), Hosts)
            .Should().Contain("auth");
    }

    [Fact]
    public void BuildPayload_欄位正確且外部網址改為通知中心()
    {
        var bytes = WebPushRules.BuildPayload(42, "待簽核", "請處理", "https://evil.example.com", "approval", 2);
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;

        root.GetProperty("title").GetString().Should().Be("待簽核");
        root.GetProperty("body").GetString().Should().Be("請處理");
        root.GetProperty("url").GetString().Should().Be(WebPushRules.DefaultClickUrl);
        root.GetProperty("tag").GetString().Should().Be("ntf-42");
        root.GetProperty("severity").GetString().Should().Be("Critical");
        root.GetProperty("category").GetString().Should().Be("approval");
        root.GetProperty("id").GetInt64().Should().Be(42);
    }

    [Fact]
    public void BuildPayload_超長中文內容_不超過加密明文上限()
    {
        var bytes = WebPushRules.BuildPayload(1, new string('通', 500), new string('知', 3000), "/a", "system", 0);
        bytes.Length.Should().BeLessThanOrEqualTo(WebPushCrypto.MaxPlaintextLength);

        using var doc = JsonDocument.Parse(bytes);
        doc.RootElement.GetProperty("title").GetString().Should().HaveLength(WebPushRules.PayloadTitleMax);
        doc.RootElement.GetProperty("body").GetString().Should().HaveLength(WebPushRules.PayloadBodyMax);
    }

    [Fact]
    public void BuildPayload_一般通知不帶force_測試推播帶force()
    {
        using var normal = JsonDocument.Parse(WebPushRules.BuildPayload(1, "t", "m", null, "system", 0));
        normal.RootElement.TryGetProperty("force", out _).Should().BeFalse();

        using var test = JsonDocument.Parse(WebPushRules.BuildPayload(null, "t", "m", null, "system", 0, forceDisplay: true));
        test.RootElement.GetProperty("force").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void BuildPayload_無通知編號_產生唯一Tag()
    {
        static string Tag(byte[] b) => JsonDocument.Parse(b).RootElement.GetProperty("tag").GetString()!;
        Tag(WebPushRules.BuildPayload(null, "t", "m", null, "system", 0))
            .Should().NotBe(Tag(WebPushRules.BuildPayload(null, "t", "m", null, "system", 0)));
    }

    [Theory]
    [InlineData(0, "normal")]
    [InlineData(1, "normal")]
    [InlineData(2, "high")]
    public void Urgency_依嚴重度對應(int severity, string expected)
    {
        WebPushRules.Urgency(severity).Should().Be(expected);
    }

    [Fact]
    public void WebPushOptions_任一金鑰缺漏_HasKeys為False()
    {
        new WebPushOptions { PublicKey = "a", PrivateKey = "b", Subject = "mailto:x@y.z" }.HasKeys.Should().BeTrue();
        new WebPushOptions { PublicKey = "a", PrivateKey = "", Subject = "mailto:x@y.z" }.HasKeys.Should().BeFalse();
        new WebPushOptions { PublicKey = "a", PrivateKey = "b", Subject = "mailto:x@y.z", Enabled = false }.HasKeys.Should().BeFalse();
    }

    private static (string P256dh, string Auth) NewClientKeys()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var q = key.ExportParameters(false).Q;
        return (WebPushCrypto.Base64UrlEncode([0x04, .. q.X!, .. q.Y!]), WebPushCrypto.Base64UrlEncode(RandomNumberGenerator.GetBytes(16)));
    }
}
