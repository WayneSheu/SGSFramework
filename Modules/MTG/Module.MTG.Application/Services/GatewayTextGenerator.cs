using System.ClientModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using SGS.Modules.MTG.Application.Options;
using SGSFramework.Core.Ai;

namespace SGS.Modules.MTG.Application.Services;

/// <summary>
/// 目前範圍（一次請求或一個背景作業）的 AI 呼叫資訊。預設為使用者操作；背景工作者與流程初審在呼叫前改寫。
/// </summary>
public sealed class MtgAiScope(IHttpContextAccessor? httpContextAccessor = null)
{
    public string Workload { get; set; } = "mtg.actions";
    public AiTaskPriority Priority { get; set; } = AiTaskPriority.High;
    public string? LabId { get; set; } = httpContextAccessor?.HttpContext.GetVerifiedLabId();
    public string? UserId { get; set; } = httpContextAccessor?.HttpContext?.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    public Guid? ProjectId { get; set; }
    public TimeSpan? MaxQueueWait { get; set; }

    /// <summary>逐字稿與簽核內容一律視為機密，不得送往雲端。</summary>
    public AiRequestContext ToContext() => new()
    {
        Module = "MTG",
        Workload = Workload,
        Priority = Priority,
        DataClass = AiDataClass.Confidential,
        LabId = LabId,
        UserId = UserId,
        ProjectId = ProjectId?.ToString(),
        MaxQueueWait = MaxQueueWait
    };
}

/// <summary>經共用 AI 閘道產生文字（<c>Meeting:Provider=Gateway</c>）：個資遮罩、排隊、備援與用量統計都由閘道處理。</summary>
public sealed class GatewayTextGenerator(IAiChatClientProvider ai, MtgAiScope scope, IOptionsMonitor<MtgOptions> options, ILogger<GatewayTextGenerator> logger) : ITextGenerator
{
    public string ModelName => ai.ModelName;

    public async Task<string> GenerateAsync(string prompt, CancellationToken cancellationToken)
    {
        // 摘要求穩定、少發揮
        var chatOptions = new ChatOptions { Temperature = 0.2f, MaxOutputTokens = Math.Clamp(options.CurrentValue.MaxOutputTokens, 256, 32768) };
        try
        {
            var response = await ai.GetChatClient().GetResponseAsync(prompt, chatOptions.WithAiContext(scope.ToContext()), cancellationToken).ConfigureAwait(false);
            var text = ReasoningRules.StripReasoning(response.Text);
            return string.IsNullOrWhiteSpace(text)
                ? throw new InvalidOperationException("模型沒有產生任何內容，可能是輸出達到上限，請調高 Meeting:MaxOutputTokens。")
                : text;
        }
        catch (Exception ex) when (ex is TimeoutRejectedException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("模型生成逾時，請稍後再試。", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or ClientResultException)
        {
            // 回應內容可能含逐字稿片段，只記錄例外型別
            logger.LogWarning("[MTG] AI 閘道呼叫失敗（{ExceptionType}）。", ex.GetType().Name);
            throw new InvalidOperationException("AI 服務暫時無法回應，請稍後再試。");
        }
    }
}
