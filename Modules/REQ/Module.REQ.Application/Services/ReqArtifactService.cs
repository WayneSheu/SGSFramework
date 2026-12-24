using System.ClientModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly.Timeout;
using SGS.Modules.REQ.Application.Ai;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Ai;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>Mermaid 圖表與 HTML 原型產出物：產生、自我修正（mermaid.parse 失敗時）、人工編修與刪除。</summary>
public sealed class ReqArtifactService(
    REQDbContext db,
    RequirementDocumentService documents,
    IAiChatClientProvider ai,
    ReqAuditWriter audit,
    TimeProvider clock,
    ILogger<ReqArtifactService> logger)
{
    /// <summary>單次產出的總時限（含排隊）；由背景作業執行，不受瀏覽器連線逾時限制。</summary>
    private static readonly TimeSpan GenerateTimeout = TimeSpan.FromMinutes(3);

    public async Task<ReqResult<IReadOnlyList<ArtifactListDto>>> ListAsync(ReqCaller caller, Guid documentId, CancellationToken ct = default)
    {
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return ReqError.NotFound();
        var list = await db.Artifacts.AsNoTracking().Where(a => a.RequirementDocId == documentId)
            .OrderByDescending(a => a.CreatedAtUtc)
            .Select(a => new ArtifactListDto(a.Id, a.Kind, a.Title, a.DocumentRevision, a.IsAiGenerated, a.SelfCorrections, a.CreatedBy, a.CreatedAtUtc, a.UpdatedAtUtc))
            .Take(100).ToListAsync(ct).ConfigureAwait(false);
        return ReqResult<IReadOnlyList<ArtifactListDto>>.Success(list);
    }

    public async Task<ReqResult<ArtifactDto>> GetAsync(ReqCaller caller, Guid artifactId, CancellationToken ct = default)
    {
        var (artifact, _, error) = await LoadAsync(caller, artifactId, edit: false, ct).ConfigureAwait(false);
        return artifact is null ? error ?? ReqError.NotFound() : ReqResult<ArtifactDto>.Success(ToDto(artifact));
    }

    /// <param name="jobId">背景執行時由排程作業服務預先建立的作業 Id；省略則自建作業（同步呼叫與測試用）。</param>
    public async Task<ReqResult<ArtifactDto>> GenerateAsync(ReqCaller caller, Guid documentId, GenerateArtifactRequest request, CancellationToken ct = default, Guid? jobId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ValidateGenerate(request) is { } invalid) return invalid;
        var diagramType = request.DiagramType ?? "flowchart";
        if (!ai.IsEnabled) return ReqError.Unavailable("AI 服務未啟用。", "REQ.AI_DISABLED");

        var docResult = await documents.GetAsync(caller, documentId, ct).ConfigureAwait(false);
        if (docResult.Value is not { } doc) return docResult.Error ?? ReqError.NotFound();
        var entity = await db.Documents.AsNoTracking().FirstAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (!RequirementDocumentService.CanEdit(caller, entity)) return ReqError.Forbidden("只有需求負責人可以產生圖表與原型。");
        if (doc.Items.Count(i => i.Category != RequirementCategory.OutOfScope) == 0)
            return ReqError.Unprocessable("REQ.NO_ITEMS", "請先建立至少一筆需求條目。");

        var (system, user) = request.Kind == ArtifactKind.Mermaid
            ? (ReqArtifactPrompts.DiagramSystem(), ReqArtifactPrompts.DiagramUser(doc, diagramType))
            : (ReqArtifactPrompts.PrototypeSystem(), ReqArtifactPrompts.PrototypeUser(doc));
        var job = await StartJobAsync(caller, documentId, request.Kind == ArtifactKind.Mermaid ? AiJobKind.Diagram : AiJobKind.Prototype, jobId, ct).ConfigureAwait(false);

        var reply = await CallAsync(caller, job, request.Kind == ArtifactKind.Mermaid ? "req.diagram" : "req.prototype", entity.ProjectId, system, user, ct).ConfigureAwait(false);
        if (reply.Error is { } err) return await FinishFailedAsync(job, err).ConfigureAwait(false);

        string content;
        if (request.Kind == ArtifactKind.Mermaid)
        {
            content = ArtifactRules.RepairMermaid(ArtifactRules.SanitizeMermaid(ArtifactRules.ExtractMermaid(reply.Text)));
            if (!ArtifactRules.LooksLikeMermaid(content))
                return await FinishFailedAsync(job, ReqError.Unprocessable("REQ.AI_INVALID_OUTPUT", "AI 未產出有效的 Mermaid 圖，請重試或手動撰寫。")).ConfigureAwait(false);
        }
        else
        {
            content = ArtifactRules.SanitizeHtml(ArtifactRules.ExtractHtml(reply.Text));
        }

        var now = clock.GetUtcNow();
        var artifact = new RequirementArtifact
        {
            Id = Guid.NewGuid(),
            RequirementDocId = documentId,
            Kind = request.Kind,
            Title = request.Kind == ArtifactKind.Mermaid ? $"{DiagramLabel(diagramType)}（第 {doc.CurrentRevision} 版）" : $"HTML 原型（第 {doc.CurrentRevision} 版）",
            Content = content,
            DocumentRevision = doc.CurrentRevision,
            IsAiGenerated = true,
            CreatedBy = caller.Name,
            CreatedAtUtc = now
        };
        db.Artifacts.Add(artifact);
        job.Status = AiJobStatus.Succeeded;
        job.CompletedAtUtc = now;
        job.Model = reply.Model ?? ai.ModelName;
        job.ResultSummary = $"{artifact.Title}，{content.Length} 字元";
        ReqAiJobService.SetResultId(job, artifact.Id);
        audit.Add(documentId, RequirementAuditAction.Artifact, caller.Name, caller.TraceId,
            detail: new { op = "generate", artifact_id = artifact.Id, kind = request.Kind.ToString(), diagram = diagramType, chars = content.Length });
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return ReqResult<ArtifactDto>.Success(ToDto(artifact));
    }

    /// <summary>產生請求的格式檢查（送出作業與執行時共用，避免兩處規則漂移）。</summary>
    public static ReqError? ValidateGenerate(GenerateArtifactRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind is not (ArtifactKind.Mermaid or ArtifactKind.HtmlPrototype))
            return ReqError.Validation("只能產生 Mermaid 圖或 HTML 原型。");
        if (request.Kind == ArtifactKind.Mermaid && (request.DiagramType ?? "flowchart") is not ("flowchart" or "sequenceDiagram" or "erDiagram" or "useCaseDiagram"))
            return ReqError.Validation("圖表類型只支援 flowchart、sequenceDiagram、erDiagram、useCaseDiagram。");
        return null;
    }

    /// <summary>前端 mermaid.parse 失敗時呼叫：把錯誤訊息交給 LLM 修正一次並存回（上限 <see cref="ArtifactRules.MaxSelfCorrections"/> 次）。</summary>
    public async Task<ReqResult<ArtifactDto>> SelfCorrectAsync(ReqCaller caller, Guid artifactId, SelfCorrectRequest request, CancellationToken ct = default, Guid? jobId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ParseError)) return ReqError.Validation("請提供 mermaid.parse 的錯誤訊息。");
        if (!ai.IsEnabled) return ReqError.Unavailable("AI 服務未啟用。", "REQ.AI_DISABLED");
        var (artifact, doc, error) = await LoadAsync(caller, artifactId, edit: true, ct).ConfigureAwait(false);
        if (artifact is null || doc is null) return error ?? ReqError.NotFound();
        if (artifact.Kind != ArtifactKind.Mermaid) return ReqError.Validation("只有 Mermaid 圖可以自我修正。");
        if (artifact.SelfCorrections >= ArtifactRules.MaxSelfCorrections)
            return ReqError.Conflict("REQ.SELF_CORRECT_LIMIT", $"已自我修正 {ArtifactRules.MaxSelfCorrections} 次，請改為手動編修。");

        var job = await StartJobAsync(caller, doc.Id, AiJobKind.SelfCorrect, jobId, ct).ConfigureAwait(false);
        var reply = await CallAsync(caller, job, "req.diagram", doc.ProjectId, ReqArtifactPrompts.DiagramSystem(), ReqArtifactPrompts.MermaidSelfCorrect(artifact.Content, request.ParseError.Trim()), ct).ConfigureAwait(false);
        if (reply.Error is { } err) return await FinishFailedAsync(job, err).ConfigureAwait(false);

        var content = ArtifactRules.RepairMermaid(ArtifactRules.SanitizeMermaid(ArtifactRules.ExtractMermaid(reply.Text)));
        if (!ArtifactRules.LooksLikeMermaid(content))
            return await FinishFailedAsync(job, ReqError.Unprocessable("REQ.AI_INVALID_OUTPUT", "AI 修正後仍不是有效的 Mermaid 圖，請手動編修。")).ConfigureAwait(false);

        var now = clock.GetUtcNow();
        artifact.Content = content;
        artifact.SelfCorrections++;
        artifact.UpdatedBy = caller.Name;
        artifact.UpdatedAtUtc = now;
        job.Status = AiJobStatus.Succeeded;
        job.CompletedAtUtc = now;
        job.Model = reply.Model ?? ai.ModelName;
        job.ResultSummary = $"第 {artifact.SelfCorrections} 次自我修正";
        ReqAiJobService.SetResultId(job, artifact.Id);
        audit.Add(doc.Id, RequirementAuditAction.Artifact, caller.Name, caller.TraceId,
            detail: new { op = "self_correct", artifact_id = artifact.Id, attempt = artifact.SelfCorrections });
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return ReqResult<ArtifactDto>.Success(ToDto(artifact));
    }

    /// <summary>人工編修 Mermaid 原始碼（HTML 原型不開放手改，避免繞過淨化流程以外的審視）。</summary>
    public async Task<ReqResult<ArtifactDto>> UpdateAsync(ReqCaller caller, Guid artifactId, UpdateArtifactRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (artifact, doc, error) = await LoadAsync(caller, artifactId, edit: true, ct).ConfigureAwait(false);
        if (artifact is null || doc is null) return error ?? ReqError.NotFound();
        if (artifact.Kind != ArtifactKind.Mermaid) return ReqError.Validation("只有 Mermaid 圖可以手動編修。");
        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 200) return ReqError.Validation("標題必填且不可超過 200 字。");
        if (string.IsNullOrWhiteSpace(request.Content) || request.Content.Length > ArtifactRules.MaxMermaidChars)
            return ReqError.Validation($"內容必填且不可超過 {ArtifactRules.MaxMermaidChars} 字元。");
        var content = ArtifactRules.SanitizeMermaid(request.Content);
        if (!ArtifactRules.LooksLikeMermaid(content)) return ReqError.Validation("第一行必須是 Mermaid 圖表類型（例如 flowchart TD）。");

        artifact.Title = title;
        artifact.Content = content;
        artifact.IsAiGenerated = false;
        artifact.UpdatedBy = caller.Name;
        artifact.UpdatedAtUtc = clock.GetUtcNow();
        audit.Add(doc.Id, RequirementAuditAction.Artifact, caller.Name, caller.TraceId, detail: new { op = "edit", artifact_id = artifact.Id });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<ArtifactDto>.Success(ToDto(artifact));
    }

    public async Task<ReqResult<bool>> DeleteAsync(ReqCaller caller, Guid artifactId, CancellationToken ct = default)
    {
        var (artifact, doc, error) = await LoadAsync(caller, artifactId, edit: true, ct).ConfigureAwait(false);
        if (artifact is null || doc is null) return error ?? ReqError.NotFound();
        db.Artifacts.Remove(artifact);
        audit.Add(doc.Id, RequirementAuditAction.Artifact, caller.Name, caller.TraceId, detail: new { op = "delete", artifact_id = artifact.Id, kind = artifact.Kind.ToString() });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<bool>.Success(true);
    }

    private async Task<(RequirementArtifact? Artifact, RequirementDocument? Doc, ReqError? Error)> LoadAsync(ReqCaller caller, Guid artifactId, bool edit, CancellationToken ct)
    {
        var artifact = edit
            ? await db.Artifacts.FirstOrDefaultAsync(a => a.Id == artifactId, ct).ConfigureAwait(false)
            : await db.Artifacts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == artifactId, ct).ConfigureAwait(false);
        if (artifact is null) return (null, null, ReqError.NotFound());
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == artifact.RequirementDocId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return (null, null, ReqError.NotFound());
        if (edit && !RequirementDocumentService.CanEdit(caller, doc)) return (null, null, ReqError.Forbidden("只有需求負責人可以修改圖表與原型。"));
        return (artifact, doc, null);
    }

    private async Task<RequirementAiJob> StartJobAsync(ReqCaller caller, Guid documentId, AiJobKind kind, Guid? existingJobId, CancellationToken ct)
    {
        if (existingJobId is { } id)
        {
            // 背景執行：作業已由排程服務建立並標為 Running，沿用同一筆（同一個 DbContext 範圍內已追蹤）
            return await db.AiJobs.FirstAsync(j => j.Id == id, ct).ConfigureAwait(false);
        }
        var now = clock.GetUtcNow();
        var job = new RequirementAiJob
        {
            Id = Guid.NewGuid(),
            RequirementDocId = documentId,
            Kind = kind,
            Status = AiJobStatus.Running, // 同步執行，不進背景佇列（Worker 重啟回收只會把 Running 標為 Fallback）
            InputHash = CanonicalJson.Sha256($"{documentId:N}:{kind}:{now.ToUnixTimeMilliseconds()}"),
            RequestedByUserId = caller.UserId,
            RequestedBy = caller.Name,
            RequestedAtUtc = now,
            StartedAtUtc = now
        };
        db.AiJobs.Add(job);
        return job;
    }

    private sealed record AiReply(string? Text, string? Model, ReqError? Error);

    private async Task<AiReply> CallAsync(ReqCaller caller, RequirementAiJob job, string workload, Guid? projectId, string system, string user, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(GenerateTimeout);
        try
        {
            // 互動式操作走 High 通道：會議收音中仍可執行，但與即時轉錄共用算力（由閘道排隊）
            var response = await ai.GetChatClient().GetResponseAsync(
                [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, ReasoningRules.AppendNoThink(user))],
                ReqAiContext.Options(caller, workload, projectId, 0.2f), timeout.Token).ConfigureAwait(false);
            var text = ReasoningRules.StripReasoning(response.Text);
            return string.IsNullOrWhiteSpace(text)
                ? new AiReply(null, response.ModelId, ReqError.Unprocessable("REQ.AI_INVALID_OUTPUT", "AI 沒有回應內容，請重試。"))
                : new AiReply(text, response.ModelId, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("REQ artifact AI timed out: Job={JobId} Kind={Kind}", job.Id, job.Kind);
            return new AiReply(null, null, ReqError.Unavailable("AI 服務忙碌或回應逾時，請稍後再試。", "REQ.AI_TIMEOUT"));
        }
        catch (Exception ex) when (ex is AiGatewayException or HttpRequestException or ClientResultException or TimeoutRejectedException or TimeoutException)
        {
            logger.LogWarning("REQ artifact AI failed: Job={JobId} Kind={Kind} Error={ErrorType}", job.Id, job.Kind, ex.GetType().Name);
            return new AiReply(null, null, ReqError.Unavailable(ex is AiGatewayException ? ex.Message : "AI 服務暫時無法回應。", "REQ.AI_UNAVAILABLE"));
        }
    }

    private async Task<ReqResult<ArtifactDto>> FinishFailedAsync(RequirementAiJob job, ReqError error)
    {
        job.Status = AiJobStatus.Failed;
        job.CompletedAtUtc = clock.GetUtcNow();
        job.Error = error.Detail.Length > 1000 ? error.Detail[..1000] : error.Detail;
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return error;
    }

    private static string DiagramLabel(string type) => type switch
    {
        "sequenceDiagram" => "循序圖",
        "erDiagram" => "資料實體圖",
        "useCaseDiagram" => "Use Case 圖",
        _ => "業務流程圖"
    };

    internal static ArtifactDto ToDto(RequirementArtifact a) =>
        new(a.Id, a.RequirementDocId, a.Kind, a.Title, a.Content, a.DocumentRevision, a.IsAiGenerated, a.SelfCorrections,
            a.Kind == ArtifactKind.HtmlPrototype ? ArtifactRules.PrototypeCsp : null, a.CreatedBy, a.CreatedAtUtc, a.UpdatedBy, a.UpdatedAtUtc);
}
