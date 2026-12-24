using System.ClientModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using SGS.Modules.REQ.Application.Ai;
using SGS.Modules.REQ.Application.Options;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Documents;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 執行一個萃取作業（由 <see cref="ReqAiWorker"/> 呼叫）：讀取來源 → 編號分段 → 逐段以 Low 優先序經 AI 閘道取得強型別輸出 →
/// 符號層整併／防幻覺 → 寫回文件草稿。任何失敗都轉 Fallback：文件回到 Draft，使用者可人工填寫，不會卡在 AiDrafting。
/// </summary>
public sealed class RequirementExtractionService(
    REQDbContext db,
    ReqAuditWriter audit,
    ReqAiQueue queue,
    IAiChatClientProvider ai,
    IMeetingTranscriptSource meetings,
    IFileManagementService files,
    IDocumentTextExtractor extractor,
    IOptions<ReqOptions> options,
    TimeProvider clock,
    ILogger<RequirementExtractionService> logger)
{
    private static readonly ActivitySource Activity = new("SGS.Modules.REQ");
    private readonly ReqOptions _options = options.Value;

    public async Task RunAsync(Guid jobId, CancellationToken ct)
    {
        var job = await db.AiJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct).ConfigureAwait(false);
        if (job is null || job.Status != AiJobStatus.Queued || job.RequirementDocId is not { } docId) return;
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == docId, ct).ConfigureAwait(false);
        if (doc is null) { await FailAsync(job, null, "需求文件已不存在。", AiJobStatus.Failed).ConfigureAwait(false); return; }

        using var activity = Activity.StartActivity("req.ai.extraction");
        activity?.SetTag("req.ai.kind", "extraction");

        var parameters = JsonSerializer.Deserialize<ExtractionParameters>(job.ParametersJson, ReqJson.Options);
        var pasted = queue.TakePastedText(jobId);
        if (parameters is null) { await FailAsync(job, doc, "作業參數損毀。", AiJobStatus.Failed).ConfigureAwait(false); return; }

        job.Status = AiJobStatus.Running;
        job.StartedAtUtc = clock.GetUtcNow();
        job.Model = ai.ModelName;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(_options.JobTimeoutMinutes));
        try
        {
            var (blocks, sourceKind, loadError) = await LoadSourceAsync(job, parameters, pasted, timeout.Token).ConfigureAwait(false);
            if (blocks is null) { await FailAsync(job, doc, loadError ?? "無法讀取來源。", AiJobStatus.Failed).ConfigureAwait(false); return; }
            if (blocks.Count == 0) { await FailAsync(job, doc, "來源沒有可萃取的文字內容（掃描檔請先 OCR）。", AiJobStatus.Failed).ConfigureAwait(false); return; }

            var knownRefs = blocks.Select(b => b.Ref).ToHashSet(StringComparer.Ordinal);
            var chunks = ExtractionMergeRules.Chunk(blocks, _options.ChunkChars);
            var truncated = chunks.Count > _options.MaxChunks;
            if (truncated) chunks = chunks.Take(_options.MaxChunks).ToList();
            activity?.SetTag("req.ai.chunks", chunks.Count);

            var outputs = new List<AiExtractionOutput>(chunks.Count);
            var failures = 0;
            string? lastError = null;
            string? modelId = null;
            var client = ai.GetChatClient();
            var aiOptions = ReqAiContext.Options("req.extraction", AiTaskPriority.Low, doc.ProjectId, parameters.LabId, job.RequestedByUserId, parameters.TraceId);
            for (var i = 0; i < chunks.Count; i++)
            {
                var messages = new List<ChatMessage>
                {
                    new(ChatRole.System, ReqPrompts.ExtractionSystem()),
                    new(ChatRole.User, ReqPrompts.ExtractionUser(doc.Title, sourceKind, chunks[i], i + 1, chunks.Count))
                };
                // 閘道對每段各自排隊：會議收音中 Low 會被擋，讓即時轉錄優先
                try
                {
                    var result = await client.GetStructuredAsync<AiExtractionOutput>(messages, aiOptions, timeout.Token).ConfigureAwait(false);
                    modelId ??= result.ModelId;
                    if (result.Value is { } value) outputs.Add(value);
                    else { failures++; lastError = result.Error; }
                }
                catch (Exception ex) when (ex is AiGatewayException or HttpRequestException or ClientResultException or TimeoutRejectedException or TimeoutException)
                {
                    failures++;
                    lastError = ex is AiGatewayException ? ex.Message : "AI 服務暫時無法回應。";
                    logger.LogWarning("REQ extraction chunk failed: Job={JobId} Chunk={Chunk} Error={ErrorType}", jobId, i + 1, ex.GetType().Name);
                    if (ex is AiGatewayException and not AiPromptRejectedException) break; // 組態或額度問題，後續段落一樣會失敗
                }
            }

            if (outputs.Count == 0)
            {
                await FailAsync(job, doc, $"AI 萃取失敗（{lastError ?? "無有效輸出"}），請改以人工填寫。", AiJobStatus.Fallback).ConfigureAwait(false);
                return;
            }

            var merged = ExtractionMergeRules.Merge(outputs, knownRefs);
            var notes = merged.Notes.ToList();
            if (failures > 0) notes.Add($"{failures}／{chunks.Count} 段萃取失敗，結果可能不完整。");
            if (truncated) notes.Add($"來源過長，只處理前 {_options.MaxChunks} 段。");

            var applied = await ApplyAsync(doc, merged, parameters.ReplaceAiItems, job.RequestedBy, timeout.Token).ConfigureAwait(false);

            job.Status = AiJobStatus.Succeeded;
            job.CompletedAtUtc = clock.GetUtcNow();
            job.Model = modelId ?? ai.ModelName;
            job.ResultSummary = Truncate($"新增 {applied.Items} 筆條目、{applied.Clarifications} 題澄清題；{string.Join(" ", notes)}", 1000);
            job.ResultJson = JsonSerializer.Serialize(new { applied.Items, applied.Clarifications, applied.Removed, chunks = chunks.Count, failures, notes }, ReqJson.Options);
            doc.Status = RequirementDocumentStatus.Draft;
            audit.Add(doc.Id, RequirementAuditAction.AiDraft, job.RequestedBy, parameters.TraceId, detail: new
            {
                op = "completed", job_id = job.Id, model = job.Model, items = applied.Items, clarifications = applied.Clarifications,
                removed = applied.Removed, chunks = chunks.Count, failures, notes
            });
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            logger.LogInformation("REQ extraction done: Job={JobId} Items={Items} Clarifications={Clarifications} Chunks={Chunks} Failures={Failures}",
                jobId, applied.Items, applied.Clarifications, chunks.Count, failures);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await FailAsync(job, doc, $"AI 作業超過 {_options.JobTimeoutMinutes} 分鐘，已中止；請改以人工填寫或縮小來源。", AiJobStatus.Fallback).ConfigureAwait(false);
        }
        catch (DocumentExtractionException ex)
        {
            await FailAsync(job, doc, ex.Message, AiJobStatus.Failed).ConfigureAwait(false);
        }
        catch (FileRejectedException ex)
        {
            await FailAsync(job, doc, ex.Message, AiJobStatus.Failed).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "REQ extraction persist failed: Job={JobId}", jobId);
            db.ChangeTracker.Clear();
            var freshJob = await db.AiJobs.FirstOrDefaultAsync(j => j.Id == jobId, CancellationToken.None).ConfigureAwait(false);
            var freshDoc = await db.Documents.FirstOrDefaultAsync(d => d.Id == docId, CancellationToken.None).ConfigureAwait(false);
            if (freshJob is not null) await FailAsync(freshJob, freshDoc, "寫入草稿失敗（資料可能已被修改），請重新執行。", AiJobStatus.Failed).ConfigureAwait(false);
        }
    }

    private async Task<(IReadOnlyList<SourceBlock>? Blocks, string Kind, string? Error)> LoadSourceAsync(
        RequirementAiJob job, ExtractionParameters p, string? pasted, CancellationToken ct)
    {
        if (p.MeetingId is { } meetingId)
        {
            var t = await meetings.GetAsync(job.RequestedByUserId, p.ViewAll, meetingId, ct).ConfigureAwait(false);
            if (t.Value is null) return (null, "會議逐字稿", t.Error ?? "無法讀取會議逐字稿。");
            var blocks = t.Value.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text))
                .Select(l => new SourceBlock(l.Ref, l.Speaker, l.Text.Trim())).ToList();
            if (blocks.Count == 0 && !string.IsNullOrWhiteSpace(t.Value.MinutesMarkdown))
                blocks = SplitText(t.Value.MinutesMarkdown, "min");
            return (blocks, "客戶訪談會議逐字稿", null);
        }

        if (p.FileId is { } fileId)
        {
            var download = await files.OpenDownloadAsync(fileId, FileAccessScope.Internal, ct).ConfigureAwait(false);
            if (download?.Content is not { } stream) return (null, "RFP", "來源檔案不存在或無法讀取。");
            await using (stream.ConfigureAwait(false))
            {
                var result = await extractor.ExtractAsync(stream, download.Metadata.OriginalFileName,
                    new DocumentExtractionLimits(_options.MaxUploadBytes), ct).ConfigureAwait(false);
                var blocks = result.Blocks.Where(b => !string.IsNullOrWhiteSpace(b.Text))
                    .Select(b => new SourceBlock(b.Ref, null, b.Text.Trim())).ToList();
                return (blocks, result.Truncated ? "RFP 文件（已截斷）" : "RFP 文件", null);
            }
        }

        if (p.PastedText)
        {
            if (string.IsNullOrWhiteSpace(pasted)) return (null, "貼上文字", "服務重新啟動，貼上的原文未保留，請重新送出。");
            return (SplitText(pasted, "txt"), "貼上的需求文字", null);
        }
        return (null, string.Empty, "未指定來源。");
    }

    /// <summary>純文字以空行／換行切段並編號（txt1、txt2…）。</summary>
    public static List<SourceBlock> SplitText(string text, string prefix)
    {
        var blocks = new List<SourceBlock>();
        var n = 0;
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            blocks.Add(new SourceBlock($"{prefix}{++n}", null, t));
        }
        return blocks;
    }

    private sealed record ApplyResult(int Items, int Clarifications, int Removed);

    /// <summary>
    /// 寫回草稿：AI 只補「尚未確認」的維度（人工已確認者不覆寫）；ReplaceAiItems 時移除未經人工修改的舊 AI 條目與仍未回覆的 AI 澄清題，
    /// 人工建立或已修改的內容一律保留。
    /// </summary>
    private async Task<ApplyResult> ApplyAsync(RequirementDocument doc, ExtractionResult merged, bool replaceAi, string actor, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var items = await db.Items.Where(i => i.RequirementDocId == doc.Id).ToListAsync(ct).ConfigureAwait(false);
        var clarifications = await db.Clarifications.Where(c => c.RequirementDocId == doc.Id).ToListAsync(ct).ConfigureAwait(false);
        var removed = 0;
        if (replaceAi)
        {
            var staleItems = items.Where(i => i.IsAiGenerated && i.UpdatedAtUtc is null).ToList();
            var staleIds = staleItems.Select(i => i.Id).ToHashSet();
            var staleClar = clarifications.Where(c => (c.IsAiGenerated && c.ResolutionStatus == ClarificationStatus.Open)
                || (c.RequirementItemId is { } iid && staleIds.Contains(iid))).ToList();
            db.Clarifications.RemoveRange(staleClar);
            db.Items.RemoveRange(staleItems);
            items = items.Except(staleItems).ToList();
            clarifications = clarifications.Except(staleClar).ToList();
            removed = staleItems.Count;
        }

        // 維度
        var data = ReqJson.ReadData(doc.DataJson);
        var dims = data.Dimensions;
        foreach (var (key, value) in merged.Dimensions.All())
            if (dims.Get(key).State != DimensionState.Confirmed) dims = dims.With(key, value);
        data = data with { Dimensions = dims, Summary = string.IsNullOrWhiteSpace(data.Summary) ? merged.Summary : data.Summary };
        doc.DataJson = ReqJson.WriteData(data);
        doc.DeploymentMode = DimensionRules.DeploymentMode(dims);

        // 條目
        var codes = items.Select(i => i.ItemCode).ToList();
        var sort = items.Count == 0 ? 0 : items.Max(i => i.SortOrder);
        var room = Math.Max(0, ItemRules.MaxItemsPerDocument - items.Count);
        var created = new List<RequirementItem>();
        foreach (var draft in merged.Items.Take(room))
        {
            var code = ItemRules.NextCode(draft.Category, codes);
            codes.Add(code);
            var entity = new RequirementItem
            {
                Id = Guid.CreateVersion7(), RequirementDocId = doc.Id, ItemCode = code,
                Category = draft.Category, MoscowPriority = draft.Moscow, Title = draft.Title, Description = draft.Description,
                AmbiguityScore = draft.AmbiguityScore, SourceRef = draft.SourceRef, IsAiGenerated = true,
                SortOrder = sort += 10, CreatedBy = actor, CreatedAtUtc = now
            };
            created.Add(entity);
            db.Items.Add(entity);
        }

        // 澄清題（維度題若已有人工題則略過）
        var clarSort = clarifications.Count == 0 ? 0 : clarifications.Max(c => c.SortOrder);
        var clarRoom = Math.Max(0, RequirementDocumentService.MaxClarificationsPerDocument - clarifications.Count);
        var addedClar = 0;
        foreach (var c in merged.Clarifications)
        {
            if (addedClar >= clarRoom) break;
            Guid? itemId = null;
            if (c.ItemIndex is { } idx)
            {
                if (idx >= created.Count) continue;
                itemId = created[idx].Id;
            }
            else if (clarifications.Any(x => x.TargetDimension == c.Target)) continue;

            db.Clarifications.Add(new RequirementClarification
            {
                Id = Guid.CreateVersion7(), RequirementDocId = doc.Id, RequirementItemId = itemId, TargetDimension = c.Target,
                QuestionText = c.Question, ScenarioOptionsJson = ReqJson.WriteOptions(c.Options), DefaultQuoteAssumption = c.DefaultQuoteAssumption,
                IsAiGenerated = true, SortOrder = clarSort += 10, CreatedBy = actor, CreatedAtUtc = now
            });
            addedClar++;
        }

        doc.UpdatedBy = actor;
        doc.UpdatedAtUtc = now;
        return new ApplyResult(created.Count, addedClar, removed);
    }

    private async Task FailAsync(RequirementAiJob job, RequirementDocument? doc, string error, AiJobStatus status)
    {
        job.Status = status;
        job.Error = Truncate(error, 1000);
        job.CompletedAtUtc = clock.GetUtcNow();
        if (doc is not null && doc.Status == RequirementDocumentStatus.AiDrafting)
        {
            doc.Status = RequirementDocumentStatus.Draft;
            audit.Add(doc.Id, RequirementAuditAction.AiDraft, job.RequestedBy, null, detail: new { op = status.ToString().ToLowerInvariant(), job_id = job.Id, error = job.Error });
        }
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        logger.LogWarning("REQ AI job ended without result: Job={JobId} Status={Status}", job.Id, status);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
