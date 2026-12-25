using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.MTG.Application.Services;

/// <summary>
/// 流程 AI 初審的本機模型實作（沿用會議模組的文字生成端點，位址僅限本機／內網）。
/// 只輸出風險分數、摘要與疑慮清單作輔助參考；算力忙碌、模型不可用或輸出無法解析時回報失敗，由流程降級人工。
/// 日誌不記錄提示詞與模型輸出內容。
/// </summary>
public sealed class WorkflowAiReviewer(ITextGenerator generator, AiComputeGate gate, ILogger<WorkflowAiReviewer> logger, MtgAiScope? aiScope = null) : IWorkflowAiReviewer
{
    private static readonly TimeSpan GateWait = TimeSpan.FromSeconds(3);
    private const int MaxPromptChars = 6000;

    public async Task<WorkflowAiReviewResult> ReviewAsync(WorkflowAiReviewRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (aiScope is not null)
        {
            aiScope.Workload = "mtg.review";
            aiScope.MaxQueueWait = GateWait;
        }

        // 走閘道時由閘道排隊（等待上限同為 GateWait），此處不得再占用算力
        await using var lease = generator is GatewayTextGenerator ? null : await gate.TryEnterAsync(GateWait, cancellationToken).ConfigureAwait(false);
        if (lease is null && generator is not GatewayTextGenerator) return Busy();

        try
        {
            var raw = await generator.GenerateAsync(BuildPrompt(request), cancellationToken).ConfigureAwait(false);
            return Parse(raw) ?? WorkflowAiReviewResult.Fail("模型輸出格式無法解析。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AiCapacityException)
        {
            return Busy();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[MTG] 流程 {ProcessId} AI 初審呼叫模型失敗。", request.ProcessId);
            return WorkflowAiReviewResult.Fail("模型服務無法使用。");
        }
    }

    private static WorkflowAiReviewResult Busy() => WorkflowAiReviewResult.Fail("本機模型算力忙碌（可能正在產生會議紀要）。");

    internal static string BuildPrompt(WorkflowAiReviewRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("你是企業內部簽核的合規初審助理。請依下列資料評估這份申請的風險，僅供人工簽核參考，你不做核准或駁回的決定。");
        sb.AppendLine("只輸出一個 JSON 物件，不要任何其他文字，格式：{\"riskScore\":0到100的整數,\"summary\":\"不超過120字的繁體中文摘要\",\"findings\":[\"疑慮1\",\"疑慮2\"]}");
        sb.AppendLine("riskScore 越高代表風險越高；資料不足時請給中間值並在 findings 說明。");
        sb.AppendLine();
        sb.AppendLine($"申請標題：{request.Title}");
        sb.AppendLine($"業務類型：{request.BusinessModule}");
        if (!string.IsNullOrWhiteSpace(request.Instruction)) sb.AppendLine($"審查重點：{request.Instruction}");
        if (request.Inputs.Count > 0)
        {
            sb.AppendLine("申請資料：");
            foreach (var (key, value) in request.Inputs) sb.AppendLine($"- {key}：{JsonSerializer.Serialize(value)}");
        }

        if (!string.IsNullOrWhiteSpace(request.Context)) sb.AppendLine($"補充說明：{request.Context}");

        var prompt = sb.ToString();
        return prompt.Length > MaxPromptChars ? prompt[..MaxPromptChars] : prompt;
    }

    /// <summary>從模型輸出擷取第一個 JSON 物件並解析；任何欄位異常皆視為無法解析</summary>
    internal static WorkflowAiReviewResult? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return null;

        try
        {
            using var doc = JsonDocument.Parse(raw[start..(end + 1)]);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("riskScore", out var score) || !score.TryGetDouble(out var value)) return null;

            var summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            var findings = new List<string>();
            if (root.TryGetProperty("findings", out var f) && f.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in f.EnumerateArray())
                {
                    var text = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(text)) findings.Add(text.Trim());
                }
            }

            return WorkflowAiReviewResult.Ok((int)Math.Round(Math.Clamp(value, 0, 100)), summary?.Trim(), findings);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
