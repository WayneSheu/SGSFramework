using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SGS.Modules.REQ.Application.Contracts;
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
/// AI 作業佇列（Singleton）：只傳作業 Id；直接貼上的原文只留在記憶體（不落 DB，避免敏感原文長期保存），
/// 服務重啟後此類作業無法恢復，由 Worker 標為失敗並請使用者重新送出。
/// </summary>
public sealed class ReqAiQueue
{
    private readonly Channel<Guid> _channel;
    private readonly Channel<Guid> _interactive;
    private readonly ConcurrentDictionary<Guid, string> _pastedText = new();

    public ReqAiQueue(IOptions<ReqOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        WorkerCount = options.Value.WorkerCount;
        _channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(options.Value.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = options.Value.WorkerCount == 1
        });
        // 互動式作業（圖表／原型／工單計畫／範疇偵測）獨立通道：不必排在長時間的萃取之後
        _interactive = Channel.CreateBounded<Guid>(new BoundedChannelOptions(options.Value.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = options.Value.WorkerCount == 1
        });
    }

    /// <summary>每條通道同時處理的作業數。</summary>
    public int WorkerCount { get; }

    public ChannelReader<Guid> Reader => _channel.Reader;

    public ChannelReader<Guid> InteractiveReader => _interactive.Reader;

    public bool TryEnqueue(Guid jobId, string? pastedText = null) => TryWrite(_channel.Writer, jobId, pastedText);

    public bool TryEnqueueInteractive(Guid jobId, string? pastedText = null) => TryWrite(_interactive.Writer, jobId, pastedText);

    private bool TryWrite(ChannelWriter<Guid> writer, Guid jobId, string? pastedText)
    {
        if (pastedText is not null) _pastedText[jobId] = pastedText;
        if (writer.TryWrite(jobId)) return true;
        _pastedText.TryRemove(jobId, out _);
        return false;
    }

    public string? TakePastedText(Guid jobId) => _pastedText.TryRemove(jobId, out var text) ? text : null;

    public bool HasPastedText(Guid jobId) => _pastedText.ContainsKey(jobId);
}

/// <summary>萃取作業參數（存於 ParametersJson；不含原文）。</summary>
public sealed record ExtractionParameters(Guid? MeetingId, Guid? FileId, bool PastedText, bool ReplaceAiItems, bool ViewAll, string? TraceId, string? LabId = null);

/// <summary>AI 作業的建立與查詢（萃取來源上傳、會議清單、作業狀態）。</summary>
public sealed class ReqAiJobService(
    REQDbContext db,
    ReqAuditWriter audit,
    ReqAiQueue queue,
    IAiChatClientProvider ai,
    IMeetingTranscriptSource meetings,
    IFileManagementService files,
    IDocumentTextExtractor extractor,
    IOptions<ReqOptions> options,
    TimeProvider clock)
{
    private readonly ReqOptions _options = options.Value;

    public async Task<IReadOnlyList<MeetingSourceDto>> SearchMeetingsAsync(ReqCaller caller, string? keyword, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!meetings.IsAvailable) return [];
        var rows = await meetings.SearchAsync(caller.UserId, caller.ViewAllProjects, keyword, 50, ct).ConfigureAwait(false);
        return rows.Select(m => new MeetingSourceDto(m.MeetingId, m.Title, m.MeetingTimeUtc, m.ProjectId, m.SegmentCount, m.HasMinutes)).ToList();
    }

    /// <summary>上傳 RFP（pdf/docx/txt）至 FMS，掛在需求文件下；回傳 FileId 供萃取使用。</summary>
    public async Task<ReqResult<UploadedSourceDto>> UploadSourceAsync(ReqCaller caller, Guid documentId, Stream content, string fileName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255) return ReqError.Validation("檔名不正確。");
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".pdf" or ".docx" or ".txt")) return ReqError.Validation("僅支援 PDF、DOCX、TXT；Markdown 請直接貼上文字。");

        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanEdit(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        if (doc.Status != RequirementDocumentStatus.Draft) return ReqError.Conflict("REQ.NOT_EDITABLE", "只有草稿可上傳來源文件。");

        try
        {
            var meta = await files.UploadAsync(new FileUploadRequest(content, Path.GetFileName(fileName), ReqFileCategories.RfpCategory,
                ReqFileCategories.ReferenceType, documentId.ToString("D")), FileAccessScope.Internal, ct).ConfigureAwait(false);
            audit.Add(documentId, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId,
                detail: new { section = "source", op = "upload", file_id = meta.Id, sha256 = meta.Sha256, size = meta.FileSize });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return ReqResult<UploadedSourceDto>.Success(new UploadedSourceDto(meta.Id, meta.OriginalFileName, meta.FileSize, meta.Sha256));
        }
        catch (FileRejectedException ex)
        {
            return ex.StatusCode == 503
                ? ReqError.Unavailable("檔案管理模組未安裝或無法使用。")
                : ReqError.Validation(ex.Message, "REQ.FILE_REJECTED");
        }
    }

    /// <summary>
    /// 送出 AI 萃取（202）：來源三擇一（會議、已上傳檔案、貼上文字）；Idempotency-Key 相同時回傳原作業。
    /// 文件轉為 AiDrafting（期間禁止編輯），完成或失敗後回到 Draft。
    /// </summary>
    public async Task<ReqResult<AiJobDto>> StartExtractionAsync(ReqCaller caller, Guid documentId, ExtractionRequest request, string? idempotencyKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        var sources = (request.MeetingId is not null ? 1 : 0) + (request.FileId is not null ? 1 : 0) + (string.IsNullOrWhiteSpace(request.Text) ? 0 : 1);
        if (sources != 1) return ReqError.Validation("請擇一指定來源：會議、已上傳的檔案，或貼上的文字。");
        if (request.Text is { } text && text.Length > _options.MaxPastedChars) return ReqError.Validation($"貼上的文字不得超過 {_options.MaxPastedChars} 字。");
        if (idempotencyKey is { Length: > 64 }) return ReqError.Validation("Idempotency-Key 不得超過 64 字元。");
        if (!ai.IsEnabled) return ReqError.Unavailable("AI 閘道未啟用，請改以人工填寫需求。", "REQ.AI_DISABLED");

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var dup = await db.AiJobs.AsNoTracking()
                .FirstOrDefaultAsync(j => j.RequestedByUserId == caller.UserId && j.IdempotencyKey == idempotencyKey, ct).ConfigureAwait(false);
            if (dup is not null)
            {
                return dup.RequirementDocId == documentId && dup.Kind == AiJobKind.Extraction
                    ? ReqResult<AiJobDto>.Success(ToDto(dup))
                    : ReqError.Conflict("REQ.IDEMPOTENCY_KEY_REUSED", "Idempotency-Key 已用於其他請求。");
            }
        }

        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanEdit(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        if (doc.Status != RequirementDocumentStatus.Draft)
            return ReqError.Conflict("REQ.NOT_EDITABLE", doc.Status == RequirementDocumentStatus.AiDrafting ? "已有 AI 作業進行中。" : "只有草稿可執行 AI 萃取。");

        var pending = await db.AiJobs.CountAsync(j => j.RequestedByUserId == caller.UserId
            && (j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running), ct).ConfigureAwait(false);
        if (pending >= _options.MaxPendingJobsPerUser)
            return new ReqError("REQ.TOO_MANY_JOBS", 429, "Too Many Requests", $"您已有 {pending} 個 AI 作業排隊中，請稍候。");

        // 來源存取驗證（排入佇列前先擋，避免 Worker 才發現無權限）
        string inputIdentity;
        string? sourceName = null;
        if (request.MeetingId is { } meetingId)
        {
            if (!meetings.IsAvailable) return ReqError.Unavailable("會議助理模組未安裝。");
            var t = await meetings.GetAsync(caller.UserId, caller.ViewAllProjects, meetingId, ct).ConfigureAwait(false);
            if (t.Value is null) return new ReqError("REQ.MEETING_UNAVAILABLE", t.StatusCode is >= 400 and < 600 ? t.StatusCode : 404, "Meeting Unavailable", t.Error ?? "無法讀取會議逐字稿。");
            if (t.Value.Lines.Count == 0 && string.IsNullOrWhiteSpace(t.Value.MinutesMarkdown)) return ReqError.Unprocessable("REQ.EMPTY_SOURCE", "此會議沒有逐字稿內容。");
            inputIdentity = $"meeting:{meetingId:N}:{t.Value.Lines.Count}";
            sourceName = t.Value.Title;
        }
        else if (request.FileId is { } fileId)
        {
            var meta = await files.GetAsync(fileId, false, FileAccessScope.Internal, ct).ConfigureAwait(false);
            if (meta is null || meta.Category != ReqFileCategories.RfpCategory
                || meta.ReferenceType != ReqFileCategories.ReferenceType || meta.ReferenceId != documentId.ToString("D"))
                return ReqError.Validation("檔案不存在或不屬於此需求文件。");
            if (!extractor.IsSupported(meta.OriginalFileName)) return ReqError.Validation("不支援的檔案格式。");
            inputIdentity = $"file:{meta.Sha256}";
            sourceName = meta.OriginalFileName;
            doc.SourceFileId = fileId;
            doc.SourceFileName = meta.OriginalFileName.Length > 255 ? meta.OriginalFileName[..255] : meta.OriginalFileName;
        }
        else
        {
            inputIdentity = $"text:{Sha256(request.Text ?? string.Empty)}";
        }

        var now = clock.GetUtcNow();
        var job = new RequirementAiJob
        {
            Id = Guid.CreateVersion7(),
            RequirementDocId = documentId,
            Kind = AiJobKind.Extraction,
            Status = AiJobStatus.Queued,
            InputHash = Sha256(inputIdentity),
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey,
            ParametersJson = JsonSerializer.Serialize(new ExtractionParameters(request.MeetingId, request.FileId,
                !string.IsNullOrWhiteSpace(request.Text), request.ReplaceAiItems, caller.ViewAllProjects, caller.TraceId, caller.LabId), ReqJson.Options),
            RequestedByUserId = caller.UserId,
            RequestedBy = caller.Name,
            RequestedAtUtc = now,
            Model = ai.ModelName
        };
        db.AiJobs.Add(job);
        if (request.MeetingId is { } mid) doc.SourceMeetingId = mid;
        doc.Status = RequirementDocumentStatus.AiDrafting;
        doc.UpdatedBy = caller.Name;
        doc.UpdatedAtUtc = now;
        audit.Add(documentId, RequirementAuditAction.AiDraft, caller.Name, caller.TraceId,
            detail: new { op = "queued", job_id = job.Id, source = request.MeetingId is not null ? "meeting" : request.FileId is not null ? "file" : "text", source_name = sourceName });

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ReqError.Concurrency();
        }
        catch (DbUpdateException)
        {
            return ReqError.Conflict("REQ.IDEMPOTENCY_KEY_REUSED", "重複的 Idempotency-Key。");
        }

        if (!queue.TryEnqueue(job.Id, string.IsNullOrWhiteSpace(request.Text) ? null : request.Text))
        {
            // 佇列已滿：作業標失敗並把文件還原為草稿
            job.Status = AiJobStatus.Failed;
            job.Error = "AI 作業佇列已滿，請稍後再試。";
            job.CompletedAtUtc = clock.GetUtcNow();
            doc.Status = RequirementDocumentStatus.Draft;
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return new ReqError("REQ.QUEUE_FULL", 429, "Too Many Requests", "AI 作業佇列已滿，請稍後再試。");
        }
        return ReqResult<AiJobDto>.Success(ToDto(job));
    }

    public async Task<ReqResult<AiJobDto>> GetJobAsync(ReqCaller caller, Guid jobId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var job = await db.AiJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct).ConfigureAwait(false);
        if (job is null) return ReqError.NotFound("AI 作業不存在。");
        if (job.RequestedByUserId != caller.UserId && !caller.ViewAllProjects)
        {
            if (job.RequirementDocId is not { } docId || !await db.Documents.AnyAsync(d => d.Id == docId && d.OwnerUserId == caller.UserId, ct).ConfigureAwait(false))
                return ReqError.NotFound("AI 作業不存在。");
        }
        return ReqResult<AiJobDto>.Success(ToDto(job));
    }

    public async Task<IReadOnlyList<AiJobDto>> ListJobsAsync(ReqCaller caller, Guid documentId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return [];
        var rows = await db.AiJobs.AsNoTracking().Where(j => j.RequirementDocId == documentId)
            .OrderByDescending(j => j.RequestedAtUtc).Take(50).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(ToDto).ToList();
    }

    internal static AiJobDto ToDto(RequirementAiJob j) => new(
        j.Id, j.RequirementDocId, j.Kind, j.Status, j.RequestedBy, j.RequestedAtUtc, j.StartedAtUtc, j.CompletedAtUtc, j.Model, j.Error, j.ResultSummary,
        ReadResultId(j.ResultJson));

    private sealed record JobResultRef(Guid? ResultId);

    /// <summary>作業產出的主要物件 Id（圖表／原型／工單計畫的 Artifact Id）；存於既有的 ResultJson，免新增欄位。</summary>
    internal static void SetResultId(RequirementAiJob job, Guid resultId) =>
        job.ResultJson = JsonSerializer.Serialize(new JobResultRef(resultId), ReqJson.Options);

    internal static Guid? ReadResultId(string? resultJson)
    {
        if (string.IsNullOrWhiteSpace(resultJson)) return null;
        try
        {
            return JsonSerializer.Deserialize<JobResultRef>(resultJson, ReqJson.Options)?.ResultId;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string Sha256(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}
