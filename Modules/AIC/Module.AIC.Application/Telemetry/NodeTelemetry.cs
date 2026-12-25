using System.Net.Http.Headers;
using SGS.Modules.AIC.Application.Options;

namespace SGS.Modules.AIC.Application.Telemetry;

/// <summary>一次節點取樣；未提供的指標為 null。</summary>
public sealed record NodeSample(int? Running, int? Waiting, double? KvCacheUsage, double? VramUsage);

/// <summary>節點遙測提供者（依引擎以 Keyed DI 選用）。節點不健康時拋 <see cref="HttpRequestException"/>。</summary>
public interface INodeTelemetryProvider
{
    Task<NodeSample> SampleAsync(AiNodeOptions node, CancellationToken cancellationToken);
}

/// <summary>共用的 HTTP 讀取：限制回應大小，位址已於組態驗證時限制在內網，且不跟隨轉址。</summary>
public sealed class NodeHttpReader(IHttpClientFactory factory)
{
    public const string ClientName = "aic.telemetry";
    public const int MaxResponseBytes = 8 * 1024 * 1024;

    public async Task<string> GetAsync(string url, string? apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var client = factory.CreateClient(ClientName);
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>引擎根位址（去除 OpenAI 相容路徑的 <c>/v1</c>）。</summary>
    public static string Root(string baseUrl)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        var url = baseUrl.Trim().TrimEnd('/');
        return url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? url[..^3] : url;
    }
}

/// <summary>一般 OpenAI 相容服務：以模型清單確認服務可用，沒有負載指標。</summary>
public sealed class OpenAiCompatibleTelemetryProvider(NodeHttpReader http, DcgmReader dcgm) : INodeTelemetryProvider
{
    public async Task<NodeSample> SampleAsync(AiNodeOptions node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        await http.GetAsync(NodeHttpReader.Root(node.BaseUrl) + "/v1/models", node.ApiKey, cancellationToken).ConfigureAwait(false);
        return new NodeSample(null, null, null, await dcgm.ReadAsync(node, cancellationToken).ConfigureAwait(false));
    }
}

/// <summary>vLLM：讀取 <c>/metrics</c>。指標名稱依 vLLM 官方文件，另相容舊版的 KV Cache 名稱。</summary>
public sealed class VllmTelemetryProvider(NodeHttpReader http, DcgmReader dcgm) : INodeTelemetryProvider
{
    private const string Running = "vllm:num_requests_running";
    private const string Waiting = "vllm:num_requests_waiting";
    private const string KvCache = "vllm:kv_cache_usage_perc";
    private const string LegacyKvCache = "vllm:gpu_cache_usage_perc";
    private static readonly HashSet<string> Names = [Running, Waiting, KvCache, LegacyKvCache];

    public async Task<NodeSample> SampleAsync(AiNodeOptions node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        var root = NodeHttpReader.Root(node.BaseUrl);
        await http.GetAsync(root + "/health", node.ApiKey, cancellationToken).ConfigureAwait(false);
        var sample = Parse(await http.GetAsync(root + "/metrics", node.ApiKey, cancellationToken).ConfigureAwait(false));
        return sample with { VramUsage = await dcgm.ReadAsync(node, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>多個引擎（data parallel）時請求數加總，KV Cache 取最高者。</summary>
    public static NodeSample Parse(string text)
    {
        var samples = PrometheusText.Parse(text, Names);
        int? Sum(string name) => samples.Any(s => s.Name == name) ? (int)samples.Where(s => s.Name == name).Sum(s => s.Value) : null;
        double? Max(string name) => samples.Any(s => s.Name == name) ? samples.Where(s => s.Name == name).Max(s => s.Value) : null;
        return new NodeSample(Sum(Running), Sum(Waiting), Max(KvCache) ?? Max(LegacyKvCache), null);
    }
}

/// <summary>選用的 DCGM exporter VRAM 使用率。以已用／（已用＋可用）計算，不受單位與指標後綴差異影響。</summary>
public sealed class DcgmReader(NodeHttpReader http)
{
    private static readonly HashSet<string> Used = ["DCGM_FI_DEV_FB_USED", "DCGM_FI_DEV_FB_USED_BYTES"];
    private static readonly HashSet<string> Free = ["DCGM_FI_DEV_FB_FREE", "DCGM_FI_DEV_FB_FREE_BYTES"];
    private static readonly HashSet<string> Names = [.. Used, .. Free];

    public async Task<double?> ReadAsync(AiNodeOptions node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (string.IsNullOrWhiteSpace(node.DcgmMetricsUrl)) return null;
        try
        {
            return Parse(await http.GetAsync(node.DcgmMetricsUrl, null, cancellationToken).ConfigureAwait(false), node.DcgmGpu, node.DcgmGpuInstance);
        }
        catch (HttpRequestException)
        {
            return null; // 只影響顯示與排序，不代表推論節點故障
        }
    }

    /// <summary>組態可用逗號列出多張 GPU；空白＝主機上全部。</summary>
    public static bool MatchesGpu(string? configured, string? gpu) =>
        string.IsNullOrWhiteSpace(configured) || configured.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(gpu, StringComparer.Ordinal);

    public static double? Parse(string text, string? gpu, string? gpuInstance)
    {
        var samples = PrometheusText.Parse(text, Names)
            .Where(s => MatchesGpu(gpu, s.Labels.GetValueOrDefault("gpu")))
            // 指定切片時只取該切片；未指定時排除切片，避免與整張 GPU 重複計算
            .Where(s => string.Equals(s.Labels.GetValueOrDefault("GPU_I_ID") ?? string.Empty, gpuInstance ?? string.Empty, StringComparison.Ordinal))
            .ToList();
        var used = samples.Where(s => Used.Contains(s.Name)).Sum(s => s.Value);
        var total = used + samples.Where(s => Free.Contains(s.Name)).Sum(s => s.Value);
        return total > 0 ? used / total : null;
    }
}
