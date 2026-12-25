using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SGSFramework.Core.Ai;

/// <summary>模型等級：由呼叫端依任務難度指定；<see cref="Auto"/> 由閘道依輸入長度與輸出格式以規則推定。</summary>
public enum AiModelTier
{
    Auto = 0,
    Light = 1,
    Standard = 2,
    Flagship = 3,
    Vision = 4
}

/// <summary>資料分級：決定內容可否離開內網。預設為最嚴格的 <see cref="Confidential"/>，呼叫端必須明確放寬。</summary>
public enum AiDataClass
{
    /// <summary>機密：只能由地端模型處理。</summary>
    Confidential = 0,

    /// <summary>內部：管理者開放後，遮罩完成才可外送。</summary>
    Internal = 1,

    /// <summary>公開資料。</summary>
    Public = 2
}

/// <summary>語意快取共用範圍；預設不快取。</summary>
public enum AiCacheScope
{
    None = 0,

    /// <summary>僅同一使用者可重用。</summary>
    User = 1,

    /// <summary>同一實驗室可重用（內容不得依使用者權限而異）。</summary>
    Lab = 2
}

/// <summary>
/// 單次 AI 呼叫的治理資訊（來源、優先序、難度、資料分級、歸屬）。以 <see cref="AiRequestContextExtensions.WithAiContext"/>
/// 附加在 <see cref="ChatOptions"/>，只在行程內傳遞，送往模型前一律移除。
/// </summary>
public sealed record AiRequestContext
{
    /// <summary>未附加治理資訊時的預設值：互動優先、機密、不快取。</summary>
    public static AiRequestContext Default { get; } = new();

    /// <summary>來源模組代碼（低基數，例如 <c>REQ</c>）。</summary>
    public string Module { get; init; } = "unknown";

    /// <summary>工作類型（低基數，例如 <c>req.extraction</c>）；閘道可依此套用個別政策。</summary>
    public string Workload { get; init; } = "unknown";

    public AiTaskPriority Priority { get; init; } = AiTaskPriority.High;
    public AiModelTier Tier { get; init; } = AiModelTier.Auto;
    public AiDataClass DataClass { get; init; } = AiDataClass.Confidential;

    /// <summary>歸屬實驗室（TenantLabId，部門別統計與預算的單位）；只能填已驗證的值。</summary>
    public string? LabId { get; init; }

    public string? ProjectId { get; init; }
    public string? UserId { get; init; }
    public string? TraceId { get; init; }

    /// <summary>最多等待算力多久；null＝一直等到取得或呼叫端取消。逾時拋 <see cref="AiCapacityException"/>。</summary>
    public TimeSpan? MaxQueueWait { get; init; }

    public AiCacheScope CacheScope { get; init; } = AiCacheScope.None;

    /// <summary>略過快取讀取（仍可寫入新結果），供重新產生或除錯使用。</summary>
    public bool BypassCache { get; init; }
}

/// <summary>本次呼叫實際使用的上游端點（由路由或算力排程決定，覆寫組態預設）。<see cref="ToString"/> 不含金鑰。</summary>
public sealed class AiUpstreamEndpoint(string name, string baseUrl, string model, string? apiKey = null, bool isCloud = false)
{
    public string Name { get; } = name;
    public string BaseUrl { get; } = baseUrl;
    public string Model { get; } = model;
    public string? ApiKey { get; } = apiKey;
    public bool IsCloud { get; } = isCloud;

    public override string ToString() => $"{Name} ({Model})";
}

public static class AiRequestContextExtensions
{
    // 閘道模組亦以此前綴附加行程內狀態
    private const string InternalPrefix = "sgs.ai.";
    private const string ContextKey = InternalPrefix + "context";
    private const string EndpointKey = InternalPrefix + "endpoint";
    private const string TraceKey = InternalPrefix + "trace";

    /// <summary>回傳附加治理資訊的複本（不改動傳入的選項）。</summary>
    public static ChatOptions WithAiContext(this ChatOptions? options, AiRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return With(options, ContextKey, context);
    }

    public static ChatOptions WithAiEndpoint(this ChatOptions? options, AiUpstreamEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return With(options, EndpointKey, endpoint);
    }

    public static AiRequestContext GetAiContext(this ChatOptions? options) =>
        options?.AdditionalProperties?.TryGetValue(ContextKey, out var v) == true && v is AiRequestContext c ? c : AiRequestContext.Default;

    public static AiUpstreamEndpoint? GetAiEndpoint(this ChatOptions? options) =>
        options?.AdditionalProperties?.TryGetValue(EndpointKey, out var v) == true ? v as AiUpstreamEndpoint : null;

    public static ChatOptions WithAiTrace(this ChatOptions? options, AiCallTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        return With(options, TraceKey, trace);
    }

    /// <summary>步驟收集器；未安裝 AI 閘道模組時為 null，各層不記錄。</summary>
    public static AiCallTrace? GetAiTrace(this ChatOptions? options) =>
        options?.AdditionalProperties?.TryGetValue(TraceKey, out var v) == true ? v as AiCallTrace : null;

    /// <summary>移除行程內專用的附加資訊；送往模型前必須呼叫。</summary>
    internal static void RemoveAiInternals(this ChatOptions options)
    {
        if (options.AdditionalProperties is null) return;
        foreach (var key in options.AdditionalProperties.Keys.Where(k => k.StartsWith(InternalPrefix, StringComparison.Ordinal)).ToList())
            options.AdditionalProperties.Remove(key);
        if (options.AdditionalProperties is { Count: 0 }) options.AdditionalProperties = null;
    }

    /// <summary>目前要求已驗證的實驗室（由授權過濾器寫入）；無法確認時回傳 null，不採信用戶端標頭。</summary>
    public static string? GetVerifiedLabId(this HttpContext? httpContext)
    {
        var raw = httpContext?.Items["TenantLabId"]?.ToString();
        return Guid.TryParse(raw, out var id) && id != Guid.Empty ? id.ToString("D") : null;
    }

    // ChatOptions.Clone 會複製 AdditionalProperties，因此不影響呼叫端持有的物件
    private static ChatOptions With(ChatOptions? options, string key, object value)
    {
        var clone = options?.Clone() ?? new ChatOptions();
        clone.AdditionalProperties = clone.AdditionalProperties is { } p ? new AdditionalPropertiesDictionary(p) : [];
        clone.AdditionalProperties[key] = value;
        return clone;
    }
}

/// <summary>Token 粗估（純函式）：供路由分級、額度預留與上游未回傳用量時使用，不是精確計數。</summary>
public static class AiTokenEstimator
{
    public static int Estimate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var ascii = 0;
        foreach (var c in text) if (c < 128) ascii++;
        // 英數約 4 字元 1 token；中日韓約 1 字 1 token
        return (ascii + 3) / 4 + (text.Length - ascii);
    }

    /// <summary>圖片以固定值估算：各家視覺模型計法不同，只求量級正確。</summary>
    public const int ImageTokens = 1024;

    public static int Estimate(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var total = 0;
        foreach (var m in messages)
        {
            total += 4;
            foreach (var c in m.Contents)
                total += c switch { TextContent t => Estimate(t.Text), FunctionResultContent r => Estimate(AiToolResults.ToText(r)), DataContent or UriContent => ImageTokens, _ => 0 };
        }
        return total;
    }
}

/// <summary>工具回傳內容的文字形式。工具（含 MCP）可能帶回外部資料，防護與遮罩須與使用者輸入一視同仁。</summary>
public static class AiToolResults
{
    // 不跳脫中文，否則規則比對不到
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string ToText(FunctionResultContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content.Result switch
        {
            null => string.Empty,
            string s => s,
            TextContent t => t.Text,
            var other => JsonSerializer.Serialize(other, Json)
        };
    }
}
