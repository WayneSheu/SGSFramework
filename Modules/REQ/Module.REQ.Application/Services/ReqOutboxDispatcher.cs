using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.REQ.Application.Options;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// REQ Outbox 投遞：<c>req.push</c>（PMS 工單／QTN 報價草稿）與 <c>req.vector.sync</c>（AnythingLLM）。
/// 下游 5xx 或連線失敗 → 指數退避重試；4xx（權限、驗證、衝突）→ 直接標記推送失敗，不重試。
/// </summary>
public sealed class ReqOutboxDispatcher(
    REQDbContext db,
    IRequirementTaskWriteback taskWriteback,
    IRequirementQuoteDraft quoteDraft,
    IAnythingLlmClient vectorStore,
    IOptionsMonitor<AnythingLlmOptions> vectorOptions,
    TimeProvider clock,
    ILogger<ReqOutboxDispatcher> logger)
{
    public const string VectorSyncEventType = "req.vector.sync";
    public const int PushMaxRetries = 8;

    public async Task<int> DispatchPendingAsync(int batchSize, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var batch = await db.OutboxMessages
            .Where(m => m.ProcessedOnUtc == null && !m.IsDead
                        && (m.Type == ReqDownstreamService.PushEventType || m.Type == VectorSyncEventType)
                        && (m.ScheduledAtUtc == null || m.ScheduledAtUtc <= now))
            .OrderBy(m => m.OccurredOnUtc).Take(Math.Clamp(batchSize, 1, 100))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var message in batch)
        {
            if (message.Type == ReqDownstreamService.PushEventType) await DispatchPushAsync(message, ct).ConfigureAwait(false);
            else await DispatchVectorAsync(message, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        return batch.Count;
    }

    private async Task DispatchPushAsync(OutboxMessage message, CancellationToken ct)
    {
        var pushId = TryRead<PushMessage>(message.Content)?.PushId;
        var push = pushId is { } id ? await db.Pushes.FirstOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false) : null;
        if (push is null || push.Status != PushStatus.Pending)
        {
            message.MarkAsProcessed(); // 已處理或資料不存在：冪等略過
            return;
        }

        push.Attempts++;
        string? error;
        int status;
        string? resultJson = null;
        var partial = false;
        try
        {
            switch (push.Target)
            {
                case PushTarget.PmsTasks:
                {
                    var request = JsonSerializer.Deserialize<RequirementTaskRequest>(push.PayloadJson, ReqJson.Options)
                        ?? throw new JsonException("推送內容為空。");
                    var result = await taskWriteback.WriteAsync(request, ct).ConfigureAwait(false);
                    (error, status) = (result.Error, result.StatusCode);
                    if (result.Value is { } value)
                    {
                        resultJson = JsonSerializer.Serialize(value, ReqJson.Options);
                        partial = value.Tasks.Any(t => !t.Succeeded) || value.DependencyErrors.Count > 0;
                    }
                    break;
                }
                case PushTarget.QtnQuote:
                {
                    var request = JsonSerializer.Deserialize<RequirementQuoteRequest>(push.PayloadJson, ReqJson.Options)
                        ?? throw new JsonException("推送內容為空。");
                    var result = await quoteDraft.CreateDraftAsync(request, ct).ConfigureAwait(false);
                    (error, status) = (result.Error, result.StatusCode);
                    if (result.Value is { } value) resultJson = JsonSerializer.Serialize(value, ReqJson.Options);
                    break;
                }
                default:
                    (error, status) = ("未知的推送目標。", 400);
                    break;
            }
        }
        catch (JsonException)
        {
            (error, status) = ("推送內容格式錯誤。", 400);
        }
        catch (Exception ex) when (ex is DbUpdateException or HttpRequestException or TimeoutException or InvalidOperationException)
        {
            // 下游暫時性錯誤：保留 Pending，交由 Outbox 退避重試
            logger.LogWarning("REQ push {PushId} attempt {Attempt} failed: {ErrorType}", push.Id, push.Attempts, ex.GetType().Name);
            (error, status) = ("下游模組暫時無法處理，將自動重試。", 503);
        }

        if (error is null)
        {
            push.Status = partial ? PushStatus.Partial : PushStatus.Succeeded;
            push.ResultJson = resultJson;
            push.Error = null;
            push.CompletedAtUtc = clock.GetUtcNow();
            message.MarkAsProcessed();
            logger.LogInformation("REQ push {PushId} to {Target} completed: {Status}", push.Id, push.Target, push.Status);
            return;
        }

        push.Error = Truncate(error, 1000);
        if (status >= 500 && push.Attempts < PushMaxRetries)
        {
            message.MarkAsFailed(push.Error, PushMaxRetries);
            return;
        }
        push.Status = PushStatus.Failed;
        push.CompletedAtUtc = clock.GetUtcNow();
        message.MarkAsProcessed();
        logger.LogWarning("REQ push {PushId} to {Target} failed with status {Status}", push.Id, push.Target, status);
    }

    private async Task DispatchVectorAsync(OutboxMessage message, CancellationToken ct)
    {
        var baselineId = TryRead<VectorSyncMessage>(message.Content)?.BaselineId;
        var baseline = baselineId is { } id ? await db.Baselines.FirstOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false) : null;
        if (baseline is null || baseline.VectorSyncStatus == VectorSyncStatus.Synced)
        {
            message.MarkAsProcessed();
            return;
        }
        if (!vectorStore.IsEnabled)
        {
            baseline.VectorSyncStatus = VectorSyncStatus.Disabled;
            message.MarkAsProcessed();
            return;
        }

        var options = vectorOptions.CurrentValue;
        baseline.VectorSyncAttempts++;
        try
        {
            var snapshot = BaselineSnapshot.Parse(baseline.CanonicalPayloadJson);
            var docId = await vectorStore.UpsertBaselineAsync(
                $"{snapshot.DocumentNo} v{baseline.BaselineVersion} {snapshot.Title}", ToVectorText(snapshot, baseline),
                new Dictionary<string, string>
                {
                    ["document_no"] = snapshot.DocumentNo,
                    ["baseline_id"] = baseline.Id.ToString("D"),
                    ["baseline_version"] = baseline.BaselineVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["sha256"] = baseline.Sha256Hash
                }, ct).ConfigureAwait(false);
            baseline.VectorDocId = Truncate(docId, 500);
            baseline.VectorSyncStatus = VectorSyncStatus.Synced;
            baseline.VectorSyncError = null;
            message.MarkAsProcessed();
        }
        catch (Exception ex) when (ex is AnythingLlmException or JsonException)
        {
            baseline.VectorSyncError = Truncate(ex.Message, 1000);
            message.MarkAsFailed(baseline.VectorSyncError, options.MaxRetries);
            baseline.VectorSyncStatus = message.IsDead ? VectorSyncStatus.Failed : VectorSyncStatus.Pending;
            logger.LogWarning("REQ vector sync for baseline {BaselineId} failed (attempt {Attempt})", baseline.Id, baseline.VectorSyncAttempts);
        }
    }

    /// <summary>向量庫文字：只放基準內容（條目、假設），作為 Scope Creep 與合約檢索的語料。</summary>
    internal static string ToVectorText(BaselineSnapshot s, RequirementBaseline b)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(s.DocumentNo).Append(' ').AppendLine(s.Title);
        sb.Append("基準版本：v").Append(b.BaselineVersion).Append("　SHA-256：").AppendLine(b.Sha256Hash);
        if (!string.IsNullOrWhiteSpace(s.Customer)) sb.Append("客戶：").AppendLine(s.Customer);
        if (!string.IsNullOrWhiteSpace(s.Summary)) sb.AppendLine().AppendLine(s.Summary);
        foreach (var group in s.Items.GroupBy(i => i.Category))
        {
            sb.AppendLine().Append("## ").AppendLine(group.Key);
            foreach (var i in group) sb.Append("- ").Append(i.Code).Append(" [").Append(i.Moscow).Append("] ").Append(i.Title).Append("：").AppendLine(i.Description);
        }
        var assumptions = s.Clarifications.Where(c => c.Status is "AcceptedAsAssumption" or "Answered").ToList();
        if (assumptions.Count > 0)
        {
            sb.AppendLine().AppendLine("## 澄清與假設");
            foreach (var c in assumptions)
                sb.Append("- ").Append(c.Question).Append(" → ").AppendLine(c.Status == "AcceptedAsAssumption" ? c.DefaultQuoteAssumption : c.ClientReply ?? c.SelectedOption ?? string.Empty);
        }
        return sb.ToString();
    }

    private static T? TryRead<T>(string content) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(content, ReqJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>背景輪詢 REQ Outbox（每 5 秒）；每輪獨立 Scope。</summary>
public sealed class ReqOutboxWorker(IServiceScopeFactory scopeFactory, ILogger<ReqOutboxWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<ReqOutboxDispatcher>();
                await dispatcher.DispatchPendingAsync(20, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or Microsoft.Data.SqlClient.SqlException)
            {
                // 資料庫暫時不可用（例如尚未遷移）：記錄後下一輪再試
                logger.LogWarning(ex, "REQ outbox dispatch round failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
