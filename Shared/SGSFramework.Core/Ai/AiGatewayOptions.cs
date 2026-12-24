using System.ComponentModel.DataAnnotations;

namespace SGSFramework.Core.Ai;

/// <summary>
/// 共用 AI 閘道組態（區段 <c>AiGateway</c>）：OpenAI 相容端點（本機 LM Studio、Ollama 的 <c>/v1</c>、vLLM…）。
/// <para>
/// 預設關閉；啟用時位址必須是本機或內網（<see cref="InternalUrlRules"/>），資料不得送往公有雲。
/// <see cref="ApiKey"/> 只能經環境變數 <c>AiGateway__ApiKey</c> 注入，不得寫入版控設定檔。
/// </para>
/// <para>
/// 逾時預設值刻意比雲端 API 長：本機 14B 模型解析長篇 RFP 常需數分鐘，45 秒總逾時會讓每次萃取都失敗；
/// 呼叫端可依場景在組態縮短。
/// </para>
/// </summary>
public sealed class AiGatewayOptions
{
    public const string SectionName = "AiGateway";

    /// <summary>是否啟用；關閉時 <see cref="IAiChatClientProvider.IsEnabled"/> 為 false，呼叫一律拋 <see cref="AiGatewayException"/>。</summary>
    public bool Enabled { get; set; }

    /// <summary>OpenAI 相容端點（可含或不含 <c>/v1</c>），例如 LM Studio <c>http://localhost:1234/v1</c>、Ollama <c>http://localhost:11434/v1</c>。</summary>
    [Required]
    public string BaseUrl { get; set; } = "http://localhost:1234/v1";

    /// <summary>模型名稱（例如 <c>qwen3:14b</c>、<c>qwen2.5-14b-instruct</c>）。</summary>
    [Required]
    public string Model { get; set; } = "qwen3:14b";

    /// <summary>API 金鑰（本機服務通常不需要）；僅允許環境變數注入。</summary>
    public string? ApiKey { get; set; }

    /// <summary>呼叫端未指定時的取樣溫度（結構化萃取求穩定）。</summary>
    [Range(0.0, 2.0)]
    public float Temperature { get; set; } = 0.1f;

    /// <summary>呼叫端未指定時的輸出上限 token 數。</summary>
    [Range(256, 65536)]
    public int MaxOutputTokens { get; set; } = 4096;

    /// <summary>推理模型（Qwen3…）是否附加 <c>/no_think</c> 關閉思考；思考會佔用輸出額度並拖慢數倍。</summary>
    public bool DisableReasoning { get; set; } = true;

    /// <summary>是否在送出前遮罩個資與憑證（身分證、信用卡、手機、Email、API Key、連線字串）。</summary>
    public bool MaskPii { get; set; } = true;

    /// <summary>單次呼叫（含重試）的總逾時秒數。</summary>
    [Range(5, 7200)]
    public int TotalTimeoutSeconds { get; set; } = 900;

    /// <summary>單次嘗試逾時秒數；須小於等於總逾時。</summary>
    [Range(5, 7200)]
    public int AttemptTimeoutSeconds { get; set; } = 600;

    /// <summary>暫時性錯誤（HTTP 429/502/503/504、連線中斷、單次逾時）的最多重試次數；400/401/403 一律不重試。</summary>
    [Range(0, 5)]
    public int MaxRetries { get; set; } = 2;

    /// <summary>重試首次等待秒數（指數退避 + Jitter）。</summary>
    [Range(0.1, 60)]
    public double RetryBaseDelaySeconds { get; set; } = 2;

    /// <summary>雲端外送總開關與主機白名單；最底層上游每次呼叫都會再檢查一次。</summary>
    public AiCloudOptions Cloud { get; set; } = new();
}

/// <summary>雲端外送政策（區段 <c>AiGateway:Cloud</c>）。預設關閉，資料不離開內網。</summary>
public sealed class AiCloudOptions
{
    public bool Enabled { get; set; }

    /// <summary>允許的雲端主機（完整主機名，不支援萬用字元），例如 <c>api.example.com</c>。</summary>
    public IList<string> AllowedHosts { get; set; } = [];

    /// <summary>雲端位址必須啟用外送、為 HTTPS、不含帳密，且主機在白名單。</summary>
    public bool IsAllowed(string? url) =>
        Enabled
        && Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && AllowedHosts.Any(h => string.Equals(h.Trim(), uri.Host, StringComparison.OrdinalIgnoreCase));
}

/// <summary>DI 服務鍵值常數。</summary>
public static class AiServiceKeys
{
    /// <summary>最底層的上游 <see cref="Microsoft.Extensions.AI.IChatClient"/>（Keyed Singleton）；整合測試以 RemoveAllKeyed 替換為 Stub，保留上層中介層行為。</summary>
    public const string UpstreamRawChatClient = "ai.upstream.raw";
}

/// <summary>AI 閘道不可用或設定錯誤（未啟用、位址不在內網…），訊息可安全顯示給使用者。</summary>
public class AiGatewayException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>在允許的等待時間內取不到算力；呼叫端應降級或稍後再試。</summary>
public sealed class AiCapacityException(string message) : AiGatewayException(message);

/// <summary>超過 Token 預算或速率上限（對應 HTTP 429）。</summary>
public sealed class AiQuotaExceededException(string message, TimeSpan? retryAfter = null) : AiGatewayException(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>提示內容被安全政策攔截（疑似提示注入或含禁止外送的詞彙）；訊息不含原文。</summary>
public sealed class AiPromptRejectedException(string message) : AiGatewayException(message);
