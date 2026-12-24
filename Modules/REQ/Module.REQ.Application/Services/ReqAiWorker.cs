using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// REQ AI 背景執行者：每條通道以 <see cref="ReqAiQueue.WorkerCount"/> 個讀者處理（預設 1；單槽 GPU 平行無益）。
/// 啟動時復原：上次中斷的 Running 作業轉 Fallback；Queued 的會議／檔案作業重新排入，貼上文字作業因原文不落地而標失敗；
/// 卡在 AiDrafting 且已無進行中作業的文件還原為 Draft。
/// </summary>
public sealed class ReqAiWorker(IServiceScopeFactory scopes, ReqAiQueue queue, TimeProvider clock, ILogger<ReqAiWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RecoverAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "REQ AI worker recovery failed");
        }
        catch (InvalidOperationException ex)
        {
            // 資料庫尚未遷移等情況：不阻擋 Host 啟動
            logger.LogError(ex, "REQ AI worker recovery skipped");
        }
        catch (Microsoft.Data.SqlClient.SqlException ex)
        {
            logger.LogError(ex, "REQ AI worker recovery skipped (database unavailable)");
        }

        // 萃取（可能長達數十分鐘）與互動式作業各自一條通道，互動式作業不必排在萃取之後；
        // GPU 槽的優先序仍由 IAiTaskScheduler 統一仲裁。
        await Task.WhenAll(Enumerable.Range(0, queue.WorkerCount).SelectMany(_ => new[]
        {
            ProcessAsync(queue.Reader, static (sp, id, ct) => sp.GetRequiredService<RequirementExtractionService>().RunAsync(id, ct), stoppingToken),
            ProcessAsync(queue.InteractiveReader, static (sp, id, ct) => sp.GetRequiredService<ReqInteractiveJobService>().RunAsync(id, ct), stoppingToken)
        })).ConfigureAwait(false);
    }

    private async Task ProcessAsync(System.Threading.Channels.ChannelReader<Guid> reader, Func<IServiceProvider, Guid, CancellationToken, Task> run, CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var jobId in reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await run(scope.ServiceProvider, jobId, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (DbUpdateException ex)
                {
                    logger.LogError(ex, "REQ AI job {JobId} failed to persist", jobId);
                }
                catch (InvalidOperationException ex)
                {
                    logger.LogError(ex, "REQ AI job {JobId} failed", jobId);
                }
                catch (Microsoft.Data.SqlClient.SqlException ex)
                {
                    logger.LogError(ex, "REQ AI job {JobId} failed (database)", jobId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 服務關閉
        }
    }

    private async Task RecoverAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<REQDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<ReqAuditWriter>();
        var now = clock.GetUtcNow();

        var open = await db.AiJobs.Where(j => j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running)
            .OrderBy(j => j.RequestedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        var requeue = new List<Guid>();
        var requeueInteractive = new List<Guid>();
        foreach (var job in open)
        {
            var pasted = job.ParametersJson.Contains("\"pasted_text\":true", StringComparison.Ordinal);
            if (job.Status == AiJobStatus.Queued && !pasted)
            {
                (job.Kind == AiJobKind.Extraction ? requeue : requeueInteractive).Add(job.Id);
                continue;
            }
            job.Status = job.Status == AiJobStatus.Running ? AiJobStatus.Fallback : AiJobStatus.Failed;
            job.Error = job.Status == AiJobStatus.Fallback ? "服務重新啟動，作業中斷；請重新執行或人工填寫。" : "服務重新啟動，貼上的原文未保留，請重新送出。";
            job.CompletedAtUtc = now;
        }

        var activeDocIds = requeue.Count == 0 ? [] : open.Where(j => j.Kind == AiJobKind.Extraction && requeue.Contains(j.Id) && j.RequirementDocId is not null)
            .Select(j => j.RequirementDocId.GetValueOrDefault()).ToHashSet();
        var stuck = await db.Documents.Where(d => d.Status == RequirementDocumentStatus.AiDrafting).ToListAsync(ct).ConfigureAwait(false);
        foreach (var doc in stuck.Where(d => !activeDocIds.Contains(d.Id)))
        {
            doc.Status = RequirementDocumentStatus.Draft;
            doc.UpdatedAtUtc = now;
            audit.Add(doc.Id, RequirementAuditAction.AiDraft, "system", null, detail: new { op = "recovered" });
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        foreach (var id in requeue)
            if (!queue.TryEnqueue(id)) logger.LogWarning("REQ AI queue full during recovery; job {JobId} stays queued", id);
        foreach (var id in requeueInteractive)
            if (!queue.TryEnqueueInteractive(id)) logger.LogWarning("REQ AI interactive queue full during recovery; job {JobId} stays queued", id);
        var requeued = requeue.Count + requeueInteractive.Count;
        if (open.Count > 0 || stuck.Count > 0)
            logger.LogInformation("REQ AI worker recovered: Requeued={Requeued} Closed={Closed} DocsReset={Docs}", requeued, open.Count - requeued, stuck.Count);
    }
}
