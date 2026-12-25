using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Options;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Ai;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 互動式作業參數（存於 ParametersJson）。呼叫者身分一併保存，背景執行時還原；
/// 貼上的原文不落地（<see cref="PastedText"/> 僅標記），與萃取作業一致。
/// </summary>
public sealed record InteractiveParameters(Guid UserId, string Name, bool ViewAll, string? TraceId, bool PastedText, string Payload, string? LabId = null);

/// <summary>SelfCorrect 作業的內容（mermaid.parse 的錯誤訊息不含需求原文）。</summary>
public sealed record SelfCorrectJobPayload(Guid ArtifactId, string ParseError);

/// <summary>TicketBreakdown 作業的內容：預計推送的專案，用於判斷是否只拆解差異。</summary>
public sealed record TicketPlanJobPayload(Guid? ProjectId);

/// <summary>
/// 長時間 AI 互動操作（圖表／原型、Mermaid 自我修正、工單計畫、範疇偵測）的非同步化：
/// 送出時只建立 Queued 作業並回 202，由 <see cref="ReqAiWorker"/> 的互動通道在背景執行，
/// 前端以作業 Id 輪詢，避免瀏覽器連線在數分鐘的 LLM 推論期間逾時。
/// </summary>
public sealed class ReqInteractiveJobService(
    REQDbContext db,
    ReqArtifactService artifacts,
    ReqDownstreamService downstream,
    ReqScopeService scope,
    ReqAiQueue queue,
    IAiChatClientProvider ai,
    IOptions<ReqOptions> options,
    TimeProvider clock,
    ILogger<ReqInteractiveJobService> logger)
{
    private readonly ReqOptions _options = options.Value;

    // ------------------------------ 送出（202） ------------------------------

    public Task<ReqResult<AiJobDto>> SubmitArtifactAsync(ReqCaller caller, Guid documentId, GenerateArtifactRequest request, string? idempotencyKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ReqArtifactService.ValidateGenerate(request) is { } invalid) return Task.FromResult<ReqResult<AiJobDto>>(invalid);
        var kind = request.Kind == ArtifactKind.Mermaid ? AiJobKind.Diagram : AiJobKind.Prototype;
        return SubmitAsync(caller, documentId, kind, JsonSerializer.Serialize(request, ReqJson.Options), pastedText: null, idempotencyKey, ct);
    }

    public async Task<ReqResult<AiJobDto>> SubmitSelfCorrectAsync(ReqCaller caller, Guid artifactId, SelfCorrectRequest request, string? idempotencyKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ParseError)) return ReqError.Validation("請提供 mermaid.parse 的錯誤訊息。");
        var documentId = await db.Artifacts.AsNoTracking().Where(a => a.Id == artifactId).Select(a => (Guid?)a.RequirementDocId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (documentId is null) return ReqError.NotFound();
        var payload = new SelfCorrectJobPayload(artifactId, request.ParseError.Trim());
        return await SubmitAsync(caller, documentId.Value, AiJobKind.SelfCorrect, JsonSerializer.Serialize(payload, ReqJson.Options), null, idempotencyKey, ct).ConfigureAwait(false);
    }

    public Task<ReqResult<AiJobDto>> SubmitTicketPlanAsync(ReqCaller caller, Guid documentId, string? idempotencyKey, CancellationToken ct = default, Guid? projectId = null) =>
        SubmitAsync(caller, documentId, AiJobKind.TicketBreakdown, JsonSerializer.Serialize(new TicketPlanJobPayload(projectId), ReqJson.Options), null, idempotencyKey, ct);

    public Task<ReqResult<AiJobDto>> SubmitScopeCheckAsync(ReqCaller caller, Guid documentId, ScopeCheckRequest request, string? idempotencyKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hasText = !string.IsNullOrWhiteSpace(request.Text);
        if (hasText == request.MeetingId is not null) return Task.FromResult<ReqResult<AiJobDto>>(ReqError.Validation("請擇一提供貼上文字或會議。"));
        if (hasText && request.Text is { Length: var len } && len > _options.MaxPastedChars)
            return Task.FromResult<ReqResult<AiJobDto>>(ReqError.Validation($"文字不可超過 {_options.MaxPastedChars} 字元。"));
        // 原文只留在記憶體佇列，ParametersJson 只存會議 Id
        var payload = JsonSerializer.Serialize(request with { Text = null }, ReqJson.Options);
        return SubmitAsync(caller, documentId, AiJobKind.ScopeCheck, payload, hasText ? request.Text : null, idempotencyKey, ct);
    }

    private async Task<ReqResult<AiJobDto>> SubmitAsync(ReqCaller caller, Guid documentId, AiJobKind kind, string payload, string? pastedText, string? idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (idempotencyKey is { Length: > 64 }) return ReqError.Validation("Idempotency-Key 不得超過 64 字元。");
        if (!ai.IsEnabled) return ReqError.Unavailable("AI 服務未啟用。", "REQ.AI_DISABLED");

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var dup = await db.AiJobs.AsNoTracking()
                .FirstOrDefaultAsync(j => j.RequestedByUserId == caller.UserId && j.IdempotencyKey == idempotencyKey, ct).ConfigureAwait(false);
            if (dup is not null)
            {
                return dup.RequirementDocId == documentId && dup.Kind == kind
                    ? ReqResult<AiJobDto>.Success(ReqAiJobService.ToDto(dup))
                    : ReqError.Conflict("REQ.IDEMPOTENCY_KEY_REUSED", "Idempotency-Key 已用於其他請求。");
            }
        }

        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        if (!RequirementDocumentService.CanEdit(caller, doc)) return ReqError.Forbidden("只有需求負責人可以執行此 AI 作業。");

        // 同一文件同類型作業只允許一筆進行中，避免連點造成重複推論
        var running = await db.AiJobs.AnyAsync(j => j.RequirementDocId == documentId && j.Kind == kind
            && (j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running), ct).ConfigureAwait(false);
        if (running) return ReqError.Conflict("REQ.JOB_IN_PROGRESS", "相同的 AI 作業正在進行中，請等待完成。");

        var pending = await db.AiJobs.CountAsync(j => j.RequestedByUserId == caller.UserId
            && (j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running), ct).ConfigureAwait(false);
        if (pending >= _options.MaxPendingJobsPerUser)
            return new ReqError("REQ.TOO_MANY_JOBS", 429, "Too Many Requests", $"您已有 {pending} 個 AI 作業排隊中，請稍候。");

        var parameters = new InteractiveParameters(caller.UserId, caller.Name, caller.ViewAllProjects, caller.TraceId, pastedText is not null, payload, caller.LabId);
        var now = clock.GetUtcNow();
        var job = new RequirementAiJob
        {
            Id = Guid.CreateVersion7(),
            RequirementDocId = documentId,
            Kind = kind,
            Status = AiJobStatus.Queued,
            InputHash = ReqAiJobService.Sha256($"{documentId:N}:{kind}:{payload}"),
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey,
            ParametersJson = JsonSerializer.Serialize(parameters, ReqJson.Options),
            RequestedByUserId = caller.UserId,
            RequestedBy = caller.Name,
            RequestedAtUtc = now,
            Model = ai.ModelName
        };
        db.AiJobs.Add(job);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return ReqError.Conflict("REQ.IDEMPOTENCY_KEY_REUSED", "重複的 Idempotency-Key。");
        }

        if (!queue.TryEnqueueInteractive(job.Id, pastedText))
        {
            job.Status = AiJobStatus.Failed;
            job.Error = "AI 作業佇列已滿，請稍後再試。";
            job.CompletedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return new ReqError("REQ.QUEUE_FULL", 429, "Too Many Requests", "AI 作業佇列已滿，請稍後再試。");
        }
        return ReqResult<AiJobDto>.Success(ReqAiJobService.ToDto(job));
    }

    // ------------------------------ 背景執行 ------------------------------

    /// <summary>由背景 Worker 呼叫：還原呼叫者身分、標為 Running、依類型分派到既有服務，結束時保證作業進入終態。</summary>
    public async Task RunAsync(Guid jobId, CancellationToken ct)
    {
        var job = await db.AiJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct).ConfigureAwait(false);
        if (job is null || job.Status != AiJobStatus.Queued || job.RequirementDocId is not { } docId) return;

        var pasted = queue.TakePastedText(jobId);
        var parameters = Deserialize<InteractiveParameters>(job.ParametersJson);
        if (parameters is null || (parameters.PastedText && pasted is null))
        {
            await FailAsync(job, parameters is null ? "作業參數損毀。" : "貼上的原文已遺失，請重新送出。").ConfigureAwait(false);
            return;
        }

        job.Status = AiJobStatus.Running;
        job.StartedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var caller = new ReqCaller(parameters.UserId, parameters.Name, parameters.ViewAll, parameters.TraceId, parameters.LabId);
        ReqError? error;
        try
        {
            error = job.Kind switch
            {
                AiJobKind.Diagram or AiJobKind.Prototype => Deserialize<GenerateArtifactRequest>(parameters.Payload) is { } generate
                    ? (await artifacts.GenerateAsync(caller, docId, generate, ct, jobId).ConfigureAwait(false)).Error
                    : ReqError.Validation("作業參數損毀。"),
                AiJobKind.SelfCorrect => Deserialize<SelfCorrectJobPayload>(parameters.Payload) is { } correct
                    ? (await artifacts.SelfCorrectAsync(caller, correct.ArtifactId, new SelfCorrectRequest(correct.ParseError), ct, jobId).ConfigureAwait(false)).Error
                    : ReqError.Validation("作業參數損毀。"),
                AiJobKind.TicketBreakdown => (await downstream.GenerateTicketPlanAsync(caller, docId, ct, jobId,
                    Deserialize<TicketPlanJobPayload>(parameters.Payload)?.ProjectId).ConfigureAwait(false)).Error,
                AiJobKind.ScopeCheck => Deserialize<ScopeCheckRequest>(parameters.Payload) is { } check
                    ? (await scope.CheckAsync(caller, docId, check with { Text = pasted }, ct, jobId).ConfigureAwait(false)).Error
                    : ReqError.Validation("作業參數損毀。"),
                _ => ReqError.Validation("不支援的作業類型。")
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // 服務關閉：作業維持 Running，下次啟動由 Worker 復原為 Fallback
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 已記錄例外型別（不含訊息，避免夾帶需求內容）並轉為作業失敗，確保前端輪詢一定會看到終態
            logger.LogError("REQ interactive job crashed: Job={JobId} Kind={Kind} Error={ErrorType}", jobId, job.Kind, ex.GetType().Name);
            await FailAsync(job, "AI 作業執行時發生未預期的錯誤，請稍後重試。").ConfigureAwait(false);
            return;
        }

        if (job.Status is AiJobStatus.Queued or AiJobStatus.Running)
        {
            // 服務在建立自己的作業前就回傳錯誤（例如基準未凍結、沒有需求條目），或成功後未標終態
            if (error is not null) await FailAsync(job, error.Detail).ConfigureAwait(false);
            else
            {
                job.Status = AiJobStatus.Succeeded;
                job.CompletedAtUtc = clock.GetUtcNow();
                await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task FailAsync(RequirementAiJob job, string message)
    {
        job.Status = AiJobStatus.Failed;
        job.Error = message.Length > 1000 ? message[..1000] : message;
        job.CompletedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static T? Deserialize<T>(string json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, ReqJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
