using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SGS.Modules.NTF.Application.WebPush;

/// <summary>
/// Web Push 加密與 VAPID 簽章（純邏輯、無 I/O，僅使用 .NET 內建密碼學）：
/// <list type="bullet">
/// <item>RFC 8291 Message Encryption for Web Push + RFC 8188 aes128gcm 內容編碼（單一記錄）</item>
/// <item>RFC 8292 VAPID：ES256 JWT，Authorization: vapid t=..., k=...</item>
/// </list>
/// 不引用第三方套件，避免外掛模組 ALC 需攜帶 / 共用額外組件。
/// </summary>
public static class WebPushCrypto
{
    /// <summary>RFC 8188 記錄大小（推播服務上限 4096 bytes）</summary>
    public const int RecordSize = 4096;

    /// <summary>標頭：salt(16) + rs(4) + idlen(1) + 發送端公鑰(65)</summary>
    public const int HeaderLength = 16 + 4 + 1 + 65;

    /// <summary>明文上限：4096 - 標頭 86 - GCM tag 16 - 分隔位元組 1</summary>
    public const int MaxPlaintextLength = RecordSize - HeaderLength - 16 - 1;

    private const int UncompressedPointLength = 65;
    private const int AuthSecretLength = 16;

    private static readonly byte[] KeyInfoPrefix = "WebPush: info\0"u8.ToArray();
    private static readonly byte[] CekInfo = "Content-Encoding: aes128gcm\0"u8.ToArray();
    private static readonly byte[] NonceInfo = "Content-Encoding: nonce\0"u8.ToArray();

    // ───────────────────────────── base64url ─────────────────────────────

    public static string Base64UrlEncode(ReadOnlySpan<byte> data) => Base64Url.EncodeToString(data);

    /// <summary>寬鬆解碼：接受 base64url 或標準 base64（含 / 不含 padding）。</summary>
    public static byte[] Base64UrlDecode(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var normalized = value.Trim().Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return Base64Url.DecodeFromChars(normalized);
    }

    public static bool TryBase64UrlDecode(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            bytes = Base64UrlDecode(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // ───────────────────────────── 金鑰 ─────────────────────────────

    /// <summary>產生一組 VAPID 金鑰（base64url）：公鑰 65 bytes 未壓縮點、私鑰 32 bytes。</summary>
    public static (string PublicKey, string PrivateKey) GenerateVapidKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(includePrivateParameters: true);
        return (Base64UrlEncode(ToUncompressedPoint(p.Q)), Base64UrlEncode(p.D!));
    }

    /// <summary>
    /// 匯入 VAPID 金鑰並以簽章 / 驗章確認公私鑰成對；格式錯誤或不成對時拋出 <see cref="CryptographicException"/>。
    /// </summary>
    public static ECDsa ImportVapidKey(string publicKey, string privateKey)
    {
        var pub = Base64UrlDecode(publicKey);
        var d = Base64UrlDecode(privateKey);
        if (!IsUncompressedPoint(pub)) throw new CryptographicException("VAPID 公鑰必須是 65 bytes 未壓縮 P-256 點。");
        if (d.Length is 0 or > 32) throw new CryptographicException("VAPID 私鑰必須是 32 bytes。");
        if (d.Length < 32) d = [.. new byte[32 - d.Length], .. d];

        var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = d,
            Q = FromUncompressedPoint(pub)
        });

        try
        {
            using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = FromUncompressedPoint(pub) });
            var probe = "vapid-key-check"u8.ToArray();
            var sig = key.SignData(probe, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (!verifier.VerifyData(probe, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new CryptographicException("VAPID 公鑰與私鑰不成對。");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>用戶端 p256dh 是否為有效的 P-256 未壓縮公鑰（含曲線上點檢查）。</summary>
    public static bool IsValidClientPublicKey(ReadOnlySpan<byte> p256dh)
    {
        if (!IsUncompressedPoint(p256dh)) return false;
        try
        {
            using var key = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = FromUncompressedPoint(p256dh) });
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or ArgumentException)
        {
            // Windows CNG 對曲線外的點會包成 PlatformNotSupportedException
            return false;
        }
    }

    public static bool IsValidAuthSecret(ReadOnlySpan<byte> auth) => auth.Length == AuthSecretLength;

    // ───────────────────────────── RFC 8291 加密 ─────────────────────────────

    /// <summary>
    /// 以 aes128gcm 加密推播內容，回傳可直接作為 HTTP Body 的位元組。
    /// <paramref name="senderKey"/> / <paramref name="salt"/> 僅供測試注入（RFC 8291 附錄 A 測試向量）；正式使用時每則訊息隨機產生。
    /// </summary>
    public static byte[] Encrypt(
        ReadOnlySpan<byte> clientPublicKey,
        ReadOnlySpan<byte> authSecret,
        ReadOnlySpan<byte> plaintext,
        ECDiffieHellman? senderKey = null,
        byte[]? salt = null)
    {
        if (!IsUncompressedPoint(clientPublicKey)) throw new ArgumentException("用戶端公鑰必須是 65 bytes 未壓縮 P-256 點。", nameof(clientPublicKey));
        if (!IsValidAuthSecret(authSecret)) throw new ArgumentException("auth secret 必須是 16 bytes。", nameof(authSecret));
        if (plaintext.Length > MaxPlaintextLength) throw new ArgumentException($"推播內容不可超過 {MaxPlaintextLength} bytes。", nameof(plaintext));
        if (salt is not null && salt.Length != 16) throw new ArgumentException("salt 必須是 16 bytes。", nameof(salt));

        using var ephemeral = senderKey is null ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256) : null;
        var asKey = senderKey ?? ephemeral!;
        salt ??= RandomNumberGenerator.GetBytes(16);

        var uaPublic = clientPublicKey.ToArray();
        var asPublic = ToUncompressedPoint(asKey.ExportParameters(false).Q);

        using var uaKey = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = FromUncompressedPoint(uaPublic) });
        var ecdhSecret = asKey.DeriveRawSecretAgreement(uaKey.PublicKey);

        // RFC 8291 §3.3：以 auth secret 混入共享秘密
        var prkKey = HKDF.Extract(HashAlgorithmName.SHA256, ecdhSecret, authSecret.ToArray());
        byte[] keyInfo = [.. KeyInfoPrefix, .. uaPublic, .. asPublic];
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);

        // RFC 8188 §2.2 / §2.3：導出內容加密金鑰與 nonce（單一記錄，序號 0）
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, CekInfo);
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, NonceInfo);

        // 最後一筆記錄以 0x02 分隔，不另加填充
        var padded = new byte[plaintext.Length + 1];
        plaintext.CopyTo(padded);
        padded[^1] = 0x02;

        var body = new byte[HeaderLength + padded.Length + 16];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16, 4), RecordSize);
        body[20] = UncompressedPointLength;
        asPublic.CopyTo(body, 21);

        using var aes = new AesGcm(cek, 16);
        aes.Encrypt(nonce, padded, body.AsSpan(HeaderLength, padded.Length), body.AsSpan(HeaderLength + padded.Length, 16));

        CryptographicOperations.ZeroMemory(ecdhSecret);
        CryptographicOperations.ZeroMemory(cek);
        return body;
    }

    // ───────────────────────────── RFC 8292 VAPID ─────────────────────────────

    /// <summary>推播服務的 audience：端點的 scheme://host[:port]</summary>
    public static string GetAudience(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return endpoint.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>產生 VAPID JWT（ES256，簽章為 IEEE P1363 r||s 64 bytes）。</summary>
    public static string CreateVapidToken(string audience, string subject, DateTimeOffset expiresAt, ECDsa signingKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(signingKey);

        var header = Base64UrlEncode("""{"typ":"JWT","alg":"ES256"}"""u8);
        var claims = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new VapidClaims(audience, expiresAt.ToUnixTimeSeconds(), subject)));
        var signingInput = $"{header}.{claims}";
        var signature = signingKey.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64UrlEncode(signature)}";
    }

    /// <summary>Authorization 標頭值：<c>vapid t=&lt;jwt&gt;, k=&lt;公鑰&gt;</c></summary>
    public static string BuildAuthorizationHeader(string token, string publicKey) => $"vapid t={token}, k={publicKey}";

    private sealed record VapidClaims(
        [property: System.Text.Json.Serialization.JsonPropertyName("aud")] string Aud,
        [property: System.Text.Json.Serialization.JsonPropertyName("exp")] long Exp,
        [property: System.Text.Json.Serialization.JsonPropertyName("sub")] string Sub);

    // ───────────────────────────── 工具 ─────────────────────────────

    private static bool IsUncompressedPoint(ReadOnlySpan<byte> point) =>
        point.Length == UncompressedPointLength && point[0] == 0x04;

    private static ECPoint FromUncompressedPoint(ReadOnlySpan<byte> point) => new()
    {
        X = point.Slice(1, 32).ToArray(),
        Y = point.Slice(33, 32).ToArray()
    };

    private static byte[] ToUncompressedPoint(ECPoint q) => [0x04, .. q.X!, .. q.Y!];
}
