using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.NTF.Application.Options;

namespace SGS.Modules.NTF.Application.WebPush;

/// <summary>推播目標（一筆瀏覽器訂閱）</summary>
public sealed record WebPushTarget(string Endpoint, string P256dh, string Auth);

public enum WebPushOutcome
{
    /// <summary>推播服務已接受（201）</summary>
    Delivered,

    /// <summary>訂閱已失效（404 / 410），應刪除</summary>
    Gone,

    /// <summary>暫時性失敗（逾時、5xx、429…），累計失敗次數</summary>
    Failed,

    /// <summary>請求被拒（400 / 403 / 413 / 端點不合法）：通常為訂閱或金鑰問題，累計失敗次數</summary>
    Rejected
}

/// <summary>Web Push 傳送器（Singleton）：負責 VAPID 簽章、內容加密與 HTTP 投遞。</summary>
public interface IWebPushSender
{
    /// <summary>VAPID 金鑰已設定且驗證通過</summary>
    bool IsEnabled { get; }

    /// <summary>前端訂閱用的 applicationServerKey（base64url）；停用時為 null</summary>
    string? PublicKey { get; }

    Task<WebPushOutcome> SendAsync(WebPushTarget target, byte[] payload, string urgency, CancellationToken cancellationToken = default);
}

public sealed class WebPushSender : IWebPushSender, IDisposable
{
    public const string HttpClientName = "ntf-webpush";

    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan TokenRenewBefore = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly WebPushOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WebPushSender> _logger;
    private readonly ECDsa? _signingKey;
    private readonly Lock _signLock = new();
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> _tokens = new(StringComparer.OrdinalIgnoreCase);

    public WebPushSender(
        IHttpClientFactory httpClientFactory,
        IOptions<WebPushOptions> options,
        TimeProvider timeProvider,
        ILogger<WebPushSender> logger)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (!_options.HasKeys)
        {
            _logger.LogInformation("[NTF] Web Push 未啟用（Notification:WebPush 的 PublicKey / PrivateKey / Subject 未設定）。");
            return;
        }

        if (!_options.Subject.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            && !_options.Subject.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogError("[NTF] Web Push 停用：Notification:WebPush:Subject 必須以 mailto: 或 https:// 開頭。");
            return;
        }

        try
        {
            _signingKey = WebPushCrypto.ImportVapidKey(_options.PublicKey, _options.PrivateKey);
            PublicKey = _options.PublicKey.Trim();
            _logger.LogInformation("[NTF] Web Push 已啟用。");
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException)
        {
            _logger.LogError("[NTF] Web Push 停用：VAPID 金鑰無效（{Reason}）。", ex.Message);
        }
    }

    public bool IsEnabled => _signingKey is not null;

    public string? PublicKey { get; }

    public async Task<WebPushOutcome> SendAsync(WebPushTarget target, byte[] payload, string urgency, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(payload);
        if (_signingKey is null || PublicKey is null) return WebPushOutcome.Failed;

        // 縱深防禦：投遞前再次確認端點（資料庫內容可能早於允許清單調整）
        if (!Uri.TryCreate(target.Endpoint, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps
            || !WebPushRules.IsAllowedHost(endpoint.Host, _options.EffectiveAllowedHosts))
        {
            return WebPushOutcome.Rejected;
        }

        byte[] body;
        try
        {
            body = WebPushCrypto.Encrypt(
                WebPushCrypto.Base64UrlDecode(target.P256dh),
                WebPushCrypto.Base64UrlDecode(target.Auth),
                payload);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or CryptographicException or PlatformNotSupportedException)
        {
            _logger.LogWarning("[NTF] Web Push 加密失敗，訂閱金鑰可能損毀：{Reason}", ex.Message);
            return WebPushOutcome.Rejected;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("Authorization", WebPushCrypto.BuildAuthorizationHeader(GetToken(endpoint), PublicKey));
        request.Headers.TryAddWithoutValidation("TTL", _options.TtlSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("Urgency", urgency);

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return Classify(response.StatusCode, endpoint.Host);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "[NTF] Web Push 連線失敗：{Host}", endpoint.Host);
            return WebPushOutcome.Failed;
        }
    }

    private WebPushOutcome Classify(HttpStatusCode status, string host)
    {
        var code = (int)status;
        if (code is >= 200 and < 300) return WebPushOutcome.Delivered;
        if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone) return WebPushOutcome.Gone;

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.RequestEntityTooLarge)
        {
            // 401/403 多半是 VAPID 金鑰與訂閱時的 applicationServerKey 不符（金鑰輪替後舊訂閱）
            _logger.LogWarning("[NTF] Web Push 被推播服務拒絕：{Host} 回應 {Status}", host, code);
            return WebPushOutcome.Rejected;
        }

        _logger.LogDebug("[NTF] Web Push 暫時性失敗：{Host} 回應 {Status}", host, code);
        return WebPushOutcome.Failed;
    }

    /// <summary>同一推播服務（audience）的 VAPID JWT 快取重用，到期前 1 小時換發。</summary>
    private string GetToken(Uri endpoint)
    {
        var audience = WebPushCrypto.GetAudience(endpoint);
        var now = _timeProvider.GetUtcNow();
        if (_tokens.TryGetValue(audience, out var cached) && cached.ExpiresAt - now > TokenRenewBefore)
            return cached.Token;

        // ECDsa 執行個體不保證執行緒安全：簽章時序列化（有快取，頻率極低）
        lock (_signLock)
        {
            if (_tokens.TryGetValue(audience, out cached) && cached.ExpiresAt - now > TokenRenewBefore)
                return cached.Token;

            var expiresAt = now.Add(TokenLifetime);
            var token = WebPushCrypto.CreateVapidToken(audience, _options.Subject.Trim(), expiresAt, _signingKey!);
            _tokens[audience] = (token, expiresAt);
            return token;
        }
    }

    public void Dispose() => _signingKey?.Dispose();
}
