using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.REQ.Application.Options;
using SGSFramework.Core.Ai;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>AnythingLLM 向量庫（只用兩支 API：上傳純文字文件、加入工作區嵌入）。</summary>
public interface IAnythingLlmClient
{
    bool IsEnabled { get; }

    /// <summary>上傳基準文字並嵌入工作區，回傳 AnythingLLM 文件位置（作為 VectorDocId）。</summary>
    Task<string> UpsertBaselineAsync(string title, string text, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default);
}

/// <summary>同步失敗（可重試）。訊息不含文件內容。</summary>
public sealed class AnythingLlmException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class AnythingLlmClient(IHttpClientFactory httpClientFactory, IOptionsMonitor<AnythingLlmOptions> options, ILogger<AnythingLlmClient> logger) : IAnythingLlmClient
{
    public const string HttpClientName = "req-anythingllm";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool IsEnabled => options.CurrentValue is { Enabled: true } o && InternalUrlRules.IsAllowed(o.BaseUrl) && !string.IsNullOrWhiteSpace(o.ApiKey);

    public async Task<string> UpsertBaselineAsync(string title, string text, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default)
    {
        var o = options.CurrentValue;
        if (!IsEnabled || o.BaseUrl is not { } baseUrl) throw new AnythingLlmException("AnythingLLM 未啟用或組態不完整。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));
        var client = httpClientFactory.CreateClient(HttpClientName);
        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", o.ApiKey);

        try
        {
            // 1. 上傳純文字文件
            var upload = new RawTextRequest(text, new Dictionary<string, string>(metadata) { ["title"] = title });
            using var uploadResponse = await client.PostAsJsonAsync("api/v1/document/raw-text", upload, Json, timeout.Token).ConfigureAwait(false);
            await EnsureAsync(uploadResponse, "上傳文件").ConfigureAwait(false);
            var uploaded = await uploadResponse.Content.ReadFromJsonAsync<RawTextResponse>(Json, timeout.Token).ConfigureAwait(false);
            var location = uploaded?.Documents?.FirstOrDefault()?.Location;
            if (string.IsNullOrWhiteSpace(location)) throw new AnythingLlmException("AnythingLLM 未回傳文件位置。");

            // 2. 加入工作區嵌入
            var embed = new UpdateEmbeddingsRequest([location], []);
            using var embedResponse = await client.PostAsJsonAsync($"api/v1/workspace/{Uri.EscapeDataString(o.Workspace)}/update-embeddings", embed, Json, timeout.Token).ConfigureAwait(false);
            await EnsureAsync(embedResponse, "更新嵌入").ConfigureAwait(false);
            return location;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("AnythingLLM request failed: Status={Status}", ex.StatusCode);
            throw new AnythingLlmException("無法連線 AnythingLLM。", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnythingLlmException("AnythingLLM 回應逾時。", ex);
        }
        catch (JsonException ex)
        {
            throw new AnythingLlmException("AnythingLLM 回應格式不正確。", ex);
        }
    }

    private static Task EnsureAsync(HttpResponseMessage response, string step) =>
        response.IsSuccessStatusCode
            ? Task.CompletedTask
            : throw new AnythingLlmException($"AnythingLLM {step}失敗（HTTP {(int)response.StatusCode}）。");

    private sealed record RawTextRequest(
        [property: JsonPropertyName("textContent")] string TextContent,
        [property: JsonPropertyName("metadata")] Dictionary<string, string> Metadata);

    private sealed record RawTextResponse([property: JsonPropertyName("documents")] List<RawTextDocument>? Documents);

    private sealed record RawTextDocument([property: JsonPropertyName("location")] string? Location);

    private sealed record UpdateEmbeddingsRequest(
        [property: JsonPropertyName("adds")] IReadOnlyList<string> Adds,
        [property: JsonPropertyName("deletes")] IReadOnlyList<string> Deletes);
}
