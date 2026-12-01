using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using SGS.Modules.NTF.Application.WebPush;

namespace SGS.Modules.NTF.Tests;

public sealed class WebPushCryptoTests
{
    // RFC 8291 附錄 A 測試向量
    private const string RfcPlaintext = "When I grow up, I want to be a watermelon";
    private const string RfcSenderPrivate = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string RfcSenderPublic = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string RfcClientPrivate = "q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94";
    private const string RfcClientPublic = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string RfcSalt = "DGv6ra1nlYgDCS1FRnbzlw";
    private const string RfcAuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";
    private const string RfcBody =
        "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    [Fact]
    public void Encrypt_RFC8291附錄A測試向量_輸出完全一致()
    {
        using var sender = ImportEcdh(RfcSenderPrivate, RfcSenderPublic);

        var body = WebPushCrypto.Encrypt(
            WebPushCrypto.Base64UrlDecode(RfcClientPublic),
            WebPushCrypto.Base64UrlDecode(RfcAuthSecret),
            Encoding.UTF8.GetBytes(RfcPlaintext),
            sender,
            WebPushCrypto.Base64UrlDecode(RfcSalt));

        WebPushCrypto.Base64UrlEncode(body).Should().Be(RfcBody);
    }

    [Fact]
    public void Encrypt_隨機金鑰_用戶端可解密還原()
    {
        using var client = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var clientPublic = ExportPoint(client);
        var auth = RandomNumberGenerator.GetBytes(16);
        var plaintext = Encoding.UTF8.GetBytes("""{"title":"待簽核","body":"報價單 Q-001 等待您核准"}""");

        var body = WebPushCrypto.Encrypt(clientPublic, auth, plaintext);
        var body2 = WebPushCrypto.Encrypt(clientPublic, auth, plaintext);

        DecryptAsClient(body, client, clientPublic, auth).Should().Equal(plaintext);
        body.Should().NotEqual(body2, "每則訊息都應使用新的 salt 與臨時金鑰");
        BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)).Should().Be(4096u);
        body[20].Should().Be(65);
    }

    [Fact]
    public void Encrypt_內容超過上限_拋出例外()
    {
        using var client = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var act = () => WebPushCrypto.Encrypt(ExportPoint(client), new byte[16], new byte[WebPushCrypto.MaxPlaintextLength + 1]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Encrypt_剛好上限_總長度為4096()
    {
        using var client = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var body = WebPushCrypto.Encrypt(ExportPoint(client), new byte[16], new byte[WebPushCrypto.MaxPlaintextLength]);
        body.Should().HaveCount(WebPushCrypto.RecordSize);
    }

    [Fact]
    public void GenerateVapidKeys_可匯入且長度正確()
    {
        var (pub, priv) = WebPushCrypto.GenerateVapidKeys();

        WebPushCrypto.Base64UrlDecode(pub).Should().HaveCount(65).And.StartWith([0x04]);
        WebPushCrypto.Base64UrlDecode(priv).Should().HaveCount(32);
        using var key = WebPushCrypto.ImportVapidKey(pub, priv);
        key.KeySize.Should().Be(256);
    }

    [Fact]
    public void ImportVapidKey_公私鑰不成對_拋出例外()
    {
        var (pub, _) = WebPushCrypto.GenerateVapidKeys();
        var (_, otherPriv) = WebPushCrypto.GenerateVapidKeys();

        var act = () => WebPushCrypto.ImportVapidKey(pub, otherPriv);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void CreateVapidToken_ES256簽章可用公鑰驗證且宣告正確()
    {
        var (pub, priv) = WebPushCrypto.GenerateVapidKeys();
        using var key = WebPushCrypto.ImportVapidKey(pub, priv);
        var exp = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        var token = WebPushCrypto.CreateVapidToken("https://fcm.googleapis.com", "mailto:admin@example.com", exp, key);

        var parts = token.Split('.');
        parts.Should().HaveCount(3);
        using var header = JsonDocument.Parse(WebPushCrypto.Base64UrlDecode(parts[0]));
        header.RootElement.GetProperty("alg").GetString().Should().Be("ES256");
        using var claims = JsonDocument.Parse(WebPushCrypto.Base64UrlDecode(parts[1]));
        claims.RootElement.GetProperty("aud").GetString().Should().Be("https://fcm.googleapis.com");
        claims.RootElement.GetProperty("sub").GetString().Should().Be("mailto:admin@example.com");
        claims.RootElement.GetProperty("exp").GetInt64().Should().Be(exp.ToUnixTimeSeconds());

        var pubBytes = WebPushCrypto.Base64UrlDecode(pub);
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = pubBytes[1..33], Y = pubBytes[33..65] }
        });
        verifier.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"),
            WebPushCrypto.Base64UrlDecode(parts[2]),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation).Should().BeTrue();
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", "https://fcm.googleapis.com")]
    [InlineData("https://updates.push.services.mozilla.com:8443/wpush/v2/x", "https://updates.push.services.mozilla.com:8443")]
    public void GetAudience_取端點的協定與主機(string endpoint, string expected)
    {
        WebPushCrypto.GetAudience(new Uri(endpoint)).Should().Be(expected);
    }

    [Fact]
    public void Base64UrlDecode_接受標準Base64與Padding()
    {
        var bytes = new byte[] { 0xfb, 0xff, 0xfe };
        WebPushCrypto.Base64UrlDecode(Convert.ToBase64String(bytes)).Should().Equal(bytes);
        WebPushCrypto.Base64UrlDecode(WebPushCrypto.Base64UrlEncode(bytes)).Should().Equal(bytes);
    }

    // ───────── 測試輔助：以用戶端（瀏覽器）角度獨立實作 RFC 8291 解密 ─────────

    private static byte[] DecryptAsClient(byte[] body, ECDiffieHellman client, byte[] clientPublic, byte[] auth)
    {
        var salt = body[..16];
        var idLen = body[20];
        var senderPublic = body[21..(21 + idLen)];
        var cipher = body[(21 + idLen)..^16];
        var tag = body[^16..];

        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = senderPublic[1..33], Y = senderPublic[33..65] }
        });
        var shared = client.DeriveRawSecretAgreement(sender.PublicKey);

        using var hmacAuth = new HMACSHA256(auth);
        var prkKey = hmacAuth.ComputeHash(shared);
        var keyInfo = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(clientPublic).Concat(senderPublic).Append((byte)1).ToArray();
        using var hmacKey = new HMACSHA256(prkKey);
        var ikm = hmacKey.ComputeHash(keyInfo);

        using var hmacSalt = new HMACSHA256(salt);
        var prk = hmacSalt.ComputeHash(ikm);
        using var hmacPrk = new HMACSHA256(prk);
        var cek = hmacPrk.ComputeHash(Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0\u0001"))[..16];
        var nonce = hmacPrk.ComputeHash(Encoding.ASCII.GetBytes("Content-Encoding: nonce\0\u0001"))[..12];

        var padded = new byte[cipher.Length];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, cipher, tag, padded);

        var end = Array.LastIndexOf(padded, (byte)0x02);
        end.Should().Be(padded.Length - 1, "最後一筆記錄應以 0x02 分隔");
        return padded[..end];
    }

    private static byte[] ExportPoint(ECDiffieHellman key)
    {
        var q = key.ExportParameters(false).Q;
        return [0x04, .. q.X!, .. q.Y!];
    }

    private static ECDiffieHellman ImportEcdh(string privateKey, string publicKey)
    {
        var pub = WebPushCrypto.Base64UrlDecode(publicKey);
        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = WebPushCrypto.Base64UrlDecode(privateKey),
            Q = new ECPoint { X = pub[1..33], Y = pub[33..65] }
        });
    }
}
