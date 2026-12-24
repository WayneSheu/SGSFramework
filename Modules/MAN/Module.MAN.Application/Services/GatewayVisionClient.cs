using System.ClientModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using SGS.Modules.MAN.Application.Options;
using SGS.Modules.MAN.Application.Rules;
using SGSFramework.Core.Ai;

namespace SGS.Modules.MAN.Application.Services;

/// <summary>目前生成作業的歸屬；由背景工作者在呼叫模型前設定。</summary>
public sealed class ManAiScope
{
    public string? LabId { get; set; }
}

/// <summary>經共用 AI 閘道看圖生成（<c>Manual:Provider=Gateway</c>）。截圖無法遮罩個資，一律視為機密並留在地端。</summary>
public sealed class GatewayVisionClient(IAiChatClientProvider ai, ManAiScope scope, IOptionsMonitor<ManOptions> options, ILogger<GatewayVisionClient> logger) : IOllamaClient
{
    /// <summary>實際模型由閘道依視覺等級決定。</summary>
    public const string DisplayModel = "AI 閘道（視覺模型）";

    // LM Studio 不支援 json_object，因此以 JSON Schema 要求輸出格式；解析器仍容忍不完全符合的輸出
    private static readonly ChatResponseFormat Format = ChatResponseFormat.ForJsonSchema(JsonDocument.Parse("""
        {"type":"object","properties":{"tooltip":{"type":"string"},"steps_markdown":{"type":"string"},"precautions":{"type":"string"}},
         "required":["tooltip","steps_markdown","precautions"],"additionalProperties":false}
        """).RootElement, "manual");

    public Task<OllamaHealth> GetHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ai.IsEnabled ? new OllamaHealth(true, [DisplayModel], null) : new OllamaHealth(false, [], "AI 閘道尚未啟用（AiGateway:Enabled=false）。"));

    public async Task<string> ChatWithImageAsync(string system, string prompt, byte[] image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        var mediaType = GenerationRules.DetectImageType(image) ?? throw new InvalidOperationException("僅支援 PNG、JPEG 或 WebP 截圖。");
        var chatOptions = new ChatOptions
        {
            Temperature = 0.3f,
            MaxOutputTokens = Math.Clamp(options.CurrentValue.MaxOutputTokens, 256, 32768),
            ResponseFormat = Format
        }.WithAiContext(new AiRequestContext
        {
            Module = "MAN",
            Workload = "man.manual",
            Priority = AiTaskPriority.Low,
            Tier = AiModelTier.Vision,
            DataClass = AiDataClass.Confidential,
            LabId = scope.LabId
        });
        try
        {
            var response = await ai.GetChatClient().GetResponseAsync(
                [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, [new TextContent(prompt), new DataContent(image, mediaType)])],
                chatOptions, cancellationToken).ConfigureAwait(false);
            return ReasoningRules.StripReasoning(response.Text);
        }
        catch (Exception ex) when (ex is TimeoutRejectedException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("生成逾時，請稍後再試。", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or ClientResultException)
        {
            logger.LogWarning("[MAN] AI 閘道呼叫失敗（{ExceptionType}）。", ex.GetType().Name);
            throw new InvalidOperationException("AI 服務暫時無法回應，請確認已載入視覺模型後再試。");
        }
    }
}
