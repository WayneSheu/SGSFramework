using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using SGS.Modules.AGW.Application.Options;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>地端文字向量服務；不可用時回傳 null，快取退回精確比對。</summary>
public interface ITextEmbedder
{
    Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>OpenAI 相容的 <c>/v1/embeddings</c>。輸入尚未遮罩，因此位址一律限制在內網。</summary>
public sealed class LocalTextEmbedder(IOptionsMonitor<AgwOptions> options, IOptionsMonitor<AiGatewayOptions> core, ILogger<LocalTextEmbedder> logger) : ITextEmbedder
{
    public async Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        var o = options.CurrentValue.Cache;
        if (string.IsNullOrWhiteSpace(o.EmbeddingModel)) return null;
        var url = string.IsNullOrWhiteSpace(o.EmbeddingBaseUrl) ? core.CurrentValue.BaseUrl : o.EmbeddingBaseUrl;
        if (!InternalUrlRules.IsAllowed(url)) return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(o.EmbeddingTimeoutSeconds));
        try
        {
            var key = core.CurrentValue.ApiKey;
            var client = new OpenAIClient(new ApiKeyCredential(string.IsNullOrWhiteSpace(key) ? "not-required" : key),
                new OpenAIClientOptions { Endpoint = ReasoningRules.BuildOpenAiEndpoint(url), RetryPolicy = new ClientRetryPolicy(maxRetries: 0) });
            var result = await client.GetEmbeddingClient(o.EmbeddingModel).GenerateEmbeddingAsync(text, cancellationToken: cts.Token).ConfigureAwait(false);
            return result.Value.ToFloats().ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("[AGW] 向量服務逾時，本次只做精確比對。");
        }
        catch (Exception ex) when (ex is ClientResultException or HttpRequestException)
        {
            logger.LogWarning("[AGW] 向量服務無法使用（{ExceptionType}），本次只做精確比對。", ex.GetType().Name);
        }
        return null;
    }
}
