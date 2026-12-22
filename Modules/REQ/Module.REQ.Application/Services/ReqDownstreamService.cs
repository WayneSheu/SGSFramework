using System.ClientModel;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly.Timeout;
using SGS.Modules.REQ.Application.Ai;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Core.Ai;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 下游整合：依凍結基準拆解 INVEST 工單（AI 草擬 → 人工確認 → 推送 PMS）、建立 QTN 報價草稿。
/// 推送一律先寫 <see cref="RequirementPush"/> 與 Outbox（同一交易），由 <see cref="ReqOutboxDispatcher"/> 至少一次執行；
/// 下游以 [REQ:...] 標記冪等，重送不會重複建立。
/// </summary>
public sealed class ReqDownstreamService(
    REQDbContext db,
    IAiChatClientProvider ai,
    IAiTaskScheduler scheduler,
    IRequirementTaskWriteback taskWriteback,
    IRequirementQuoteDraft quoteDraft,
    ReqAuditWriter audit,
    TimeProvider clock,
    ILogger<ReqDownstreamService> logger)
{
    public const string PushEventType = "req.push";
    private static readonly TimeSpan GenerateTimeout = TimeSpan.FromMinutes(5);

    // ---------------------------------- 工單計畫 ----------------------------------

    /// <param name="jobId">背景執行時由排程作業服務預先建立的作業 Id；省略則自建作業（同步呼叫與測試用）。</param>
    public async Task<ReqResult<TicketPlanDto>> GenerateTicketPlanAsync(ReqCaller caller, Guid documentId, CancellationToken ct = default, Guid? jobId = null)
    {
        if (!ai.IsEnabled) return ReqError.Unavailable("AI 服務未啟用。", "REQ.AI_DISABLED");
        var (doc, baseline, error) = await LoadFrozenAsync(caller, documentId, edit: true, ct).ConfigureAwait(false);
        if (doc is null || baseline is null) return error ?? ReqError.NotFound();
        var snapshot = BaselineSnapshot.Parse(baseline.CanonicalPayloadJson);
        if (!snapshot.Items.Any(i => i.InScope)) return ReqError.Unprocessable("REQ.NO_ITEMS", "基準沒有範圍內的需求條目。");

        var now = clock.GetUtcNow();
        RequirementAiJob job;
        if (jobId is { } existing)
        {
            job = await db.AiJobs.FirstAsync(j => j.Id == existing, ct).ConfigureAwait(false);
            job.InputHash = baseline.Sha256Hash;
        }
        else
        {
            job = new RequirementAiJob
            {
                Id = Guid.NewGuid(), RequirementDocId = documentId, Kind = AiJobKind.TicketBreakdown, Status = AiJobStatus.Running,
                InputHash = baseline.Sha256Hash, RequestedByUserId = caller.UserId, RequestedBy = caller.Name, RequestedAtUtc = now, StartedAtUtc = now
            };
            db.AiJobs.Add(job);
        }

        AiStructuredResult<AiTicketPlanOutput> result;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(GenerateTimeout);
            try
            {
                await using var lease = await scheduler.AcquireAsync(AiTaskPriority.High, timeout.Token).ConfigureAwait(false);
                result = await ai.GetChatClient().GetStructuredAsync<AiTicketPlanOutput>(
                    [new ChatMessage(ChatRole.System, ReqDownstreamPrompts.TicketSystem()),
                     new ChatMessage(ChatRole.User, ReasoningRules.AppendNoThink(ReqDownstreamPrompts.TicketUser(snapshot)))],
                    new ChatOptions { Temperature = 0.1f }, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return await FailJobAsync(job, ReqError.Unavailable("AI 服務忙碌或回應逾時，請稍後再試。", "REQ.AI_TIMEOUT")).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AiGatewayException or HttpRequestException or ClientResultException or TimeoutRejectedException or TimeoutException)
            {
                logger.LogWarning("REQ ticket breakdown failed: Job={JobId} Error={ErrorType}", job.Id, ex.GetType().Name);
                return await FailJobAsync(job, ReqError.Unavailable("AI 服務暫時無法回應。", "REQ.AI_UNAVAILABLE")).ConfigureAwait(false);
            }
        }
        if (result.Value is not { } output || output.Epics.Count == 0)
            return await FailJobAsync(job, ReqError.Unprocessable("REQ.AI_INVALID_OUTPUT", "AI 未產出有效的工單計畫，請重試。")).ConfigureAwait(false);

        var plan = TicketPlanRules.Normalize(new TicketPlan { BaselineId = baseline.Id, Epics = output.Epics });
        var issues = TicketPlanRules.Validate(plan, snapshot);
        now = clock.GetUtcNow();
        var artifact = new RequirementArtifact
        {
            Id = Guid.NewGuid(), RequirementDocId = documentId, Kind = ArtifactKind.TicketPlan,
            Title = $"工單計畫（基準 v{baseline.BaselineVersion}）", Content = TicketPlanRules.Serialize(plan),
            DocumentRevision = baseline.DocumentRevision, IsAiGenerated = true, CreatedBy = caller.Name, CreatedAtUtc = now
        };
        db.Artifacts.Add(artifact);
        job.Status = AiJobStatus.Succeeded;
        job.CompletedAtUtc = now;
        job.Model = result.ModelId ?? ai.ModelName;
        job.ResultSummary = $"{plan.Epics.Count} 個 Epic、{plan.Epics.Sum(e => e.Tickets.Count)} 張工單，{issues.Count(i => i.Severity == "error")} 個錯誤";
        ReqAiJobService.SetResultId(job, artifact.Id);
        audit.Add(documentId, RequirementAuditAction.Artifact, caller.Name, caller.TraceId,
            detail: new { op = "ticket_plan", artifact_id = artifact.Id, baseline_id = baseline.Id, epics = plan.Epics.Count });
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return ReqResult<TicketPlanDto>.Success(ToPlanDto(artifact, plan, issues));
    }

    public async Task<ReqResult<TicketPlanDto>> GetTicketPlanAsync(ReqCaller caller, Guid artifactId, CancellationToken ct = default)
    {
        var (artifact, plan, snapshot, error) = await LoadPlanAsync(caller, artifactId, edit: false, ct).ConfigureAwait(false);
        if (artifact is null || plan is null || snapshot is null) return error ?? ReqError.NotFound();
        return ReqResult<TicketPlanDto>.Success(ToPlanDto(artifact, plan, TicketPlanRules.Validate(plan, snapshot)));
    }

    /// <summary>人工修訂工單計畫（基準 Id 以伺服器既有值為準）。驗證錯誤仍可儲存，但不能推送。</summary>
    public async Task<ReqResult<TicketPlanDto>> UpdateTicketPlanAsync(ReqCaller caller, Guid artifactId, UpdateTicketPlanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Plan);
        var (artifact, existing, snapshot, error) = await LoadPlanAsync(caller, artifactId, edit: true, ct).ConfigureAwait(false);
        if (artifact is null || existing is null || snapshot is null) return error ?? ReqError.NotFound();
        var plan = TicketPlanRules.Normalize(request.Plan with { BaselineId = existing.BaselineId });
        var content = TicketPlanRules.Serialize(plan);
        if (content.Length > 500_000) return ReqError.Validation("工單計畫過大。");
        artifact.Content = content;
        artifact.IsAiGenerated = false;
        artifact.UpdatedBy = caller.Name;
        artifact.UpdatedAtUtc = clock.GetUtcNow();
        audit.Add(artifact.RequirementDocId, RequirementAuditAction.Artifact, caller.Name, caller.TraceId, detail: new { op = "ticket_plan_edit", artifact_id = artifact.Id });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<TicketPlanDto>.Success(ToPlanDto(artifact, plan, TicketPlanRules.Validate(plan, snapshot)));
    }

    // ---------------------------------- 推送 ----------------------------------

    public async Task<ReqResult<PushDto>> PushTicketsAsync(ReqCaller caller, Guid documentId, PushTicketsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!taskWriteback.IsAvailable) return ReqError.Unavailable("專案管理模組（PMS）未安裝，無法寫入工單。", "REQ.PMS_UNAVAILABLE");
        var (doc, baseline, error) = await LoadFrozenAsync(caller, documentId, edit: true, ct).ConfigureAwait(false);
        if (doc is null || baseline is null) return error ?? ReqError.NotFound();
        var (artifact, plan, snapshot, planError) = await LoadPlanAsync(caller, request.ArtifactId, edit: false, ct).ConfigureAwait(false);
        if (artifact is null || plan is null || snapshot is null) return planError ?? ReqError.NotFound();
        if (artifact.RequirementDocId != documentId) return ReqError.NotFound("工單計畫不屬於此需求文件。");
        if (plan.BaselineId != baseline.Id)
            return ReqError.Conflict("REQ.PLAN_STALE", "工單計畫不是依目前生效的基準產生，請重新拆解。");
        var issues = TicketPlanRules.Validate(plan, snapshot);
        if (TicketPlanRules.HasErrors(issues))
            return ReqError.Unprocessable("REQ.PLAN_INVALID", string.Join(" ", issues.Where(i => i.Severity == "error").Take(5).Select(i => i.Message)));
        var projectId = request.ProjectId ?? doc.ProjectId;
        if (projectId is not { } pid || pid == Guid.Empty) return ReqError.Validation("請指定要寫入的 PMS 專案。");

        var payload = new RequirementTaskRequest(pid, baseline.Id, doc.DocumentNo, baseline.BaselineVersion, baseline.Sha256Hash,
            request.StartDate, caller.UserId, caller.Name, TicketPlanRules.ToContract(plan));
        return await EnqueueAsync(caller, doc, baseline, PushTarget.PmsTasks, pid, JsonSerializer.Serialize(payload, ReqJson.Options),
            RequirementAuditAction.TicketPush, ct).ConfigureAwait(false);
    }

    public async Task<ReqResult<PushDto>> PushQuoteAsync(ReqCaller caller, Guid documentId, PushQuoteRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!quoteDraft.IsAvailable) return ReqError.Unavailable("報價管理模組（QTN）未安裝，無法建立報價草稿。", "REQ.QTN_UNAVAILABLE");
        var (doc, baseline, error) = await LoadFrozenAsync(caller, documentId, edit: true, ct).ConfigureAwait(false);
        if (doc is null || baseline is null) return error ?? ReqError.NotFound();
        var opportunityId = request.OpportunityId ?? doc.OpportunityId;
        if (opportunityId is not { } oid || oid == Guid.Empty) return ReqError.Validation("請指定報價的商機。");
        var snapshot = BaselineSnapshot.Parse(baseline.CanonicalPayloadJson);
        var (items, assumptions, outOfScope, errors) = QuoteDraftRules.Build(snapshot);
        if (errors.Count > 0) return ReqError.Unprocessable("REQ.QUOTE_INVALID", string.Join(" ", errors.Take(5)));

        var payload = new RequirementQuoteRequest(oid, baseline.Id, doc.DocumentNo, baseline.BaselineVersion, baseline.Sha256Hash,
            $"{doc.Title}（{doc.DocumentNo} 基準 v{baseline.BaselineVersion}）", caller.UserId, caller.Name, items, assumptions, outOfScope);
        return await EnqueueAsync(caller, doc, baseline, PushTarget.QtnQuote, oid, JsonSerializer.Serialize(payload, ReqJson.Options),
            RequirementAuditAction.QuotePush, ct).ConfigureAwait(false);
    }

    public async Task<ReqResult<IReadOnlyList<PushDto>>> ListPushesAsync(ReqCaller caller, Guid documentId, CancellationToken ct = default)
    {
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return ReqError.NotFound();
        var baselineIds = await db.Baselines.AsNoTracking().Where(b => b.RequirementDocId == documentId).Select(b => b.Id).ToListAsync(ct).ConfigureAwait(false);
        var list = await db.Pushes.AsNoTracking().Where(p => baselineIds.Contains(p.BaselineId))
            .OrderByDescending(p => p.RequestedAtUtc).Take(100).ToListAsync(ct).ConfigureAwait(false);
        return ReqResult<IReadOnlyList<PushDto>>.Success(list.Select(ToPushDto).ToList());
    }

    private async Task<ReqResult<PushDto>> EnqueueAsync(ReqCaller caller, RequirementDocument doc, RequirementBaseline baseline, PushTarget target,
        Guid targetId, string payloadJson, RequirementAuditAction action, CancellationToken ct)
    {
        var inFlight = await db.Pushes.AnyAsync(p => p.BaselineId == baseline.Id && p.Target == target && p.TargetId == targetId && p.Status == PushStatus.Pending, ct)
            .ConfigureAwait(false);
        if (inFlight) return ReqError.Conflict("REQ.PUSH_IN_PROGRESS", "相同目標的推送仍在處理中，請稍候。");

        var now = clock.GetUtcNow();
        var push = new RequirementPush
        {
            Id = Guid.NewGuid(), BaselineId = baseline.Id, Target = target, TargetId = targetId, Status = PushStatus.Pending,
            PayloadJson = payloadJson, RequestedByUserId = caller.UserId, RequestedBy = Truncate(caller.Name, 256), RequestedAtUtc = now
        };
        db.Pushes.Add(push);
        db.OutboxMessages.Add(new OutboxMessage
        {
            CorrelationId = push.Id.ToString("D"), CausationId = action.ToString(), Type = PushEventType,
            Content = JsonSerializer.Serialize(new PushMessage(push.Id), ReqJson.Options), OccurredOnUtc = now.UtcDateTime
        });
        audit.Add(doc.Id, action, caller.Name, caller.TraceId, afterHash: baseline.Sha256Hash,
            detail: new { push_id = push.Id, baseline_id = baseline.Id, target = target.ToString(), target_id = targetId });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<PushDto>.Success(ToPushDto(push));
    }

    // ---------------------------------- 共用 ----------------------------------

    /// <summary>載入狀態為已凍結且有生效基準的文件。</summary>
    internal async Task<(RequirementDocument? Doc, RequirementBaseline? Baseline, ReqError? Error)> LoadFrozenAsync(ReqCaller caller, Guid documentId, bool edit, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return (null, null, ReqError.NotFound("需求文件不存在。"));
        if (edit && !RequirementDocumentService.CanEdit(caller, doc)) return (null, null, ReqError.Forbidden("只有需求負責人可以執行此操作。"));
        if (doc.Status != RequirementDocumentStatus.Frozen || doc.ActiveBaselineId is not { } baselineId)
            return (null, null, ReqError.Conflict("REQ.NOT_FROZEN", "需求文件尚未凍結基準。"));
        var baseline = await db.Baselines.AsNoTracking().FirstOrDefaultAsync(b => b.Id == baselineId, ct).ConfigureAwait(false);
        if (baseline is null) return (null, null, ReqError.NotFound("找不到生效的基準。"));
        if (CanonicalJson.Sha256(baseline.CanonicalPayloadJson) != baseline.Sha256Hash)
            return (null, null, ReqError.Conflict("REQ.BASELINE_TAMPERED", "基準內容與雜湊不符，已停止下游整合，請聯絡管理者。"));
        return (doc, baseline, null);
    }

    private async Task<(RequirementArtifact? Artifact, TicketPlan? Plan, BaselineSnapshot? Snapshot, ReqError? Error)> LoadPlanAsync(
        ReqCaller caller, Guid artifactId, bool edit, CancellationToken ct)
    {
        var artifact = edit
            ? await db.Artifacts.FirstOrDefaultAsync(a => a.Id == artifactId && a.Kind == ArtifactKind.TicketPlan, ct).ConfigureAwait(false)
            : await db.Artifacts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == artifactId && a.Kind == ArtifactKind.TicketPlan, ct).ConfigureAwait(false);
        if (artifact is null) return (null, null, null, ReqError.NotFound("工單計畫不存在。"));
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == artifact.RequirementDocId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return (null, null, null, ReqError.NotFound("工單計畫不存在。"));
        if (edit && !RequirementDocumentService.CanEdit(caller, doc)) return (null, null, null, ReqError.Forbidden("只有需求負責人可以修改工單計畫。"));
        TicketPlan plan;
        try
        {
            plan = TicketPlanRules.Parse(artifact.Content);
        }
        catch (JsonException)
        {
            return (null, null, null, ReqError.Unprocessable("REQ.PLAN_CORRUPT", "工單計畫內容無法解析。"));
        }
        if (plan.BaselineId is not { } baselineId) return (null, null, null, ReqError.Unprocessable("REQ.PLAN_CORRUPT", "工單計畫缺少基準。"));
        var baseline = await db.Baselines.AsNoTracking().FirstOrDefaultAsync(b => b.Id == baselineId, ct).ConfigureAwait(false);
        if (baseline is null) return (null, null, null, ReqError.NotFound("工單計畫的基準不存在。"));
        return (artifact, plan, BaselineSnapshot.Parse(baseline.CanonicalPayloadJson), null);
    }

    private async Task<ReqResult<TicketPlanDto>> FailJobAsync(RequirementAiJob job, ReqError error)
    {
        job.Status = AiJobStatus.Failed;
        job.CompletedAtUtc = clock.GetUtcNow();
        job.Error = Truncate(error.Detail, 1000);
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return error;
    }

    private static TicketPlanDto ToPlanDto(RequirementArtifact a, TicketPlan plan, IReadOnlyList<PlanIssue> issues) =>
        new(a.Id, plan.BaselineId ?? Guid.Empty, plan, issues, plan.Epics.Sum(e => e.Tickets.Sum(t => t.StoryPoints)), a.UpdatedAtUtc ?? a.CreatedAtUtc);

    internal static PushDto ToPushDto(RequirementPush p) =>
        new(p.Id, p.BaselineId, p.Target, p.TargetId, p.Status, p.Attempts, p.Error, Summary(p), p.RequestedBy, p.RequestedAtUtc, p.CompletedAtUtc);

    private static string? Summary(RequirementPush p)
    {
        if (string.IsNullOrWhiteSpace(p.ResultJson)) return null;
        try
        {
            if (p.Target == PushTarget.PmsTasks && JsonSerializer.Deserialize<RequirementTaskBatchResult>(p.ResultJson, ReqJson.Options) is { } t)
                return $"工單 {t.Tasks.Count(x => x.Succeeded)}/{t.Tasks.Count}（既有 {t.Tasks.Count(x => x.AlreadyExisted)}），依賴 {t.DependenciesCreated} 條"
                       + (t.DependencyErrors.Count > 0 ? $"，依賴錯誤 {t.DependencyErrors.Count}" : string.Empty);
            if (p.Target == PushTarget.QtnQuote && JsonSerializer.Deserialize<RequirementQuoteResult>(p.ResultJson, ReqJson.Options) is { } q)
                return $"報價 {q.QuoteNo}{(q.AlreadyExisted ? "（既有）" : string.Empty)}";
        }
        catch (JsonException)
        {
            return null;
        }
        return null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>Outbox 內容只放推送 Id；實際 Payload 存在 Pushes 表。</summary>
public sealed record PushMessage(Guid PushId);

/// <summary>Outbox 內容：基準向量同步。</summary>
public sealed record VectorSyncMessage(Guid BaselineId);
