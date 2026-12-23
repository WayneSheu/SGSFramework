using System.ClientModel;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using SGS.Modules.REQ.Application.Ai;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Options;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Ai;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 範疇蔓延（Scope Creep）偵測：以凍結基準比對新對話／文字，LLM 判讀後經規則層過濾（信心門檻、來源參照須存在、條目代碼須在基準內），
/// 人工確認後經 <see cref="IChangeRequestIntake"/> 於 PMS 開立 CR（標記 [REQ-FINDING:id] 冪等），或忽略。
/// </summary>
public sealed class ReqScopeService(
    REQDbContext db,
    ReqDownstreamService downstream,
    IAiChatClientProvider ai,
    IAiTaskScheduler scheduler,
    IMeetingTranscriptSource meetings,
    IChangeRequestIntake changeRequests,
    ReqAuditWriter audit,
    IOptions<ReqOptions> options,
    TimeProvider clock,
    ILogger<ReqScopeService> logger)
{
    /// <summary>單次偵測最多送模型的分段數（互動式操作，避免長時間佔用 GPU）。</summary>
    public const int MaxChunks = 8;
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromMinutes(8);

    /// <param name="jobId">背景執行時由排程作業服務預先建立的作業 Id；省略則自建作業（同步呼叫與測試用）。</param>
    public async Task<ReqResult<ScopeCheckResultDto>> CheckAsync(ReqCaller caller, Guid documentId, ScopeCheckRequest request, CancellationToken ct = default, Guid? jobId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hasText = !string.IsNullOrWhiteSpace(request.Text);
        if (hasText == request.MeetingId is not null) return ReqError.Validation("請擇一提供貼上文字或會議。");
        if (hasText && request.Text is { Length: var len } && len > options.Value.MaxPastedChars)
            return ReqError.Validation($"文字不可超過 {options.Value.MaxPastedChars} 字元。");
        if (!ai.IsEnabled) return ReqError.Unavailable("AI 服務未啟用。", "REQ.AI_DISABLED");

        var (doc, baseline, error) = await downstream.LoadFrozenAsync(caller, documentId, edit: true, ct).ConfigureAwait(false);
        if (doc is null || baseline is null) return error ?? ReqError.NotFound();
        var snapshot = BaselineSnapshot.Parse(baseline.CanonicalPayloadJson);

        List<SourceBlock> blocks;
        ScopeSourceKind kind;
        if (request.MeetingId is { } meetingId)
        {
            var transcript = await meetings.GetAsync(caller.UserId, caller.ViewAllProjects, meetingId, ct).ConfigureAwait(false);
            if (transcript.Value is not { } t) return new ReqError("REQ.MEETING_UNAVAILABLE", transcript.StatusCode, "Meeting Unavailable", transcript.Error ?? "無法讀取會議逐字稿。");
            blocks = t.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).Select(l => new SourceBlock($"{meetingId:N}:{l.Ref}", l.Speaker, l.Text.Trim())).ToList();
            if (blocks.Count == 0 && !string.IsNullOrWhiteSpace(t.MinutesMarkdown))
                blocks = RequirementExtractionService.SplitText(t.MinutesMarkdown, $"{meetingId:N}:min");
            kind = ScopeSourceKind.Meeting;
        }
        else
        {
            blocks = RequirementExtractionService.SplitText(request.Text ?? string.Empty, "txt");
            kind = ScopeSourceKind.Text;
        }
        if (blocks.Count == 0) return ReqError.Validation("來源沒有可比對的內容。");

        // 模型看到的參照用短代碼（會議前綴只用於儲存），避免長 Guid 被抄錯
        var shortRefs = blocks.Select((b, i) => b with { Ref = kind == ScopeSourceKind.Meeting ? b.Ref[(b.Ref.IndexOf(':', StringComparison.Ordinal) + 1)..] : b.Ref }).ToList();
        var chunks = ExtractionMergeRules.Chunk(shortRefs, options.Value.ChunkChars);
        var truncated = chunks.Count > MaxChunks;
        var used = chunks.Take(MaxChunks).ToList();

        var now = clock.GetUtcNow();
        var inputHash = CanonicalJson.Sha256(string.Join('\n', shortRefs.Select(b => b.Text)));
        RequirementAiJob job;
        if (jobId is { } existing)
        {
            job = await db.AiJobs.FirstAsync(j => j.Id == existing, ct).ConfigureAwait(false);
            job.InputHash = inputHash;
        }
        else
        {
            job = new RequirementAiJob
            {
                Id = Guid.NewGuid(), RequirementDocId = documentId, Kind = AiJobKind.ScopeCheck, Status = AiJobStatus.Running,
                InputHash = inputHash, RequestedByUserId = caller.UserId, RequestedBy = caller.Name, RequestedAtUtc = now, StartedAtUtc = now
            };
            db.AiJobs.Add(job);
        }

        var raw = new List<ScopeFindingDraft>();
        string? model = null;
        var failures = 0;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(CheckTimeout);
            try
            {
                await using var lease = await scheduler.AcquireAsync(AiTaskPriority.High, timeout.Token).ConfigureAwait(false);
                foreach (var chunk in used)
                {
                    var result = await ai.GetChatClient().GetStructuredAsync<AiScopeOutput>(
                        [new ChatMessage(ChatRole.System, ReqDownstreamPrompts.ScopeSystem()),
                         new ChatMessage(ChatRole.User, ReasoningRules.AppendNoThink(ReqDownstreamPrompts.ScopeUser(snapshot, chunk)))],
                        new ChatOptions { Temperature = 0.1f }, timeout.Token).ConfigureAwait(false);
                    model ??= result.ModelId;
                    if (result.Value is not { } output) { failures++; continue; }
                    raw.AddRange(output.Findings.Select(f => new ScopeFindingDraft(f.SourceRef.Trim(), string.Empty, f.Verdict.Trim(),
                        f.MatchedItemCodes, (byte)Math.Clamp(f.Confidence, 0, 5), f.Rationale)));
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return await FailAsync(job, ReqError.Unavailable("AI 服務忙碌或回應逾時，請稍後再試。", "REQ.AI_TIMEOUT")).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AiGatewayException or HttpRequestException or ClientResultException or TimeoutRejectedException or TimeoutException)
            {
                logger.LogWarning("REQ scope check failed: Job={JobId} Error={ErrorType}", job.Id, ex.GetType().Name);
                return await FailAsync(job, ReqError.Unavailable("AI 服務暫時無法回應。", "REQ.AI_UNAVAILABLE")).ConfigureAwait(false);
            }
        }
        if (failures == used.Count)
            return await FailAsync(job, ReqError.Unprocessable("REQ.AI_INVALID_OUTPUT", "AI 未產出有效的判讀結果，請重試。")).ConfigureAwait(false);

        var blockText = used.SelectMany(c => c).ToDictionary(b => b.Ref, b => b.Text, StringComparer.Ordinal);
        var accepted = ScopeRules.Filter(raw, blockText, snapshot);
        now = clock.GetUtcNow();
        var prefix = request.MeetingId is { } mid ? $"{mid:N}:" : string.Empty;
        var findings = accepted.Select(f => new ScopeCreepFinding
        {
            Id = Guid.NewGuid(), RequirementDocId = documentId, BaselineId = baseline.Id, SourceKind = kind,
            SourceRef = Truncate(prefix + f.SourceRef, 128), Excerpt = f.Excerpt,
            MatchedItemCodes = f.MatchedItemCodes.Count == 0 ? null : Truncate(string.Join(',', f.MatchedItemCodes), 500),
            Verdict = f.Verdict == "OutOfScope" ? ScopeVerdict.OutOfScope : ScopeVerdict.NewRequirement,
            Confidence = f.Confidence, Rationale = f.Rationale.Length == 0 ? "（模型未提供理由）" : f.Rationale,
            Disposition = ScopeDisposition.Pending, CreatedBy = caller.Name, CreatedAtUtc = now
        }).ToList();
        db.ScopeFindings.AddRange(findings);
        job.Status = AiJobStatus.Succeeded;
        job.CompletedAtUtc = now;
        job.Model = model ?? ai.ModelName;
        job.ResultSummary = $"比對 {blockText.Count} 段，{findings.Count} 筆疑似範疇蔓延{(truncated ? "（來源過長已截斷）" : string.Empty)}";
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return ReqResult<ScopeCheckResultDto>.Success(new ScopeCheckResultDto(baseline.Id, blockText.Count, findings.Count, truncated, findings.Select(ToDto).ToList()));
    }

    public async Task<ReqResult<IReadOnlyList<ScopeFindingDto>>> ListAsync(ReqCaller caller, Guid documentId, bool pendingOnly, CancellationToken ct = default)
    {
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return ReqError.NotFound();
        var query = db.ScopeFindings.AsNoTracking().Where(f => f.RequirementDocId == documentId);
        if (pendingOnly) query = query.Where(f => f.Disposition == ScopeDisposition.Pending);
        var list = await query.OrderByDescending(f => f.CreatedAtUtc).ThenByDescending(f => f.Confidence).Take(200).ToListAsync(ct).ConfigureAwait(false);
        return ReqResult<IReadOnlyList<ScopeFindingDto>>.Success(list.Select(ToDto).ToList());
    }

    public async Task<ReqResult<ScopeFindingDto>> IgnoreAsync(ReqCaller caller, Guid findingId, DisposeFindingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (finding, error) = await LoadPendingAsync(caller, findingId, ct).ConfigureAwait(false);
        if (finding is null) return error ?? ReqError.NotFound();
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500) return ReqError.Validation("請填寫忽略理由（500 字以內）。");
        finding.Disposition = ScopeDisposition.Ignored;
        finding.UpdatedBy = caller.Name;
        finding.UpdatedAtUtc = clock.GetUtcNow();
        audit.Add(finding.RequirementDocId, RequirementAuditAction.CrAmend, caller.Name, caller.TraceId,
            detail: new { op = "scope_ignore", finding_id = finding.Id, reason });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<ScopeFindingDto>.Success(ToDto(finding));
    }

    /// <summary>於 PMS 開 CR：描述引用基準文件、版本、雜湊與相關條目；下游以 [REQ-FINDING:id] 冪等，重試不會重複開單。</summary>
    public async Task<ReqResult<ScopeFindingDto>> OpenChangeRequestAsync(ReqCaller caller, Guid findingId, CancellationToken ct = default)
    {
        if (!changeRequests.IsAvailable) return ReqError.Unavailable("專案管理模組（PMS）未安裝，無法開立變更需求。", "REQ.PMS_UNAVAILABLE");
        var (finding, error) = await LoadPendingAsync(caller, findingId, ct).ConfigureAwait(false);
        if (finding is null) return error ?? ReqError.NotFound();
        var doc = await db.Documents.AsNoTracking().FirstAsync(d => d.Id == finding.RequirementDocId, ct).ConfigureAwait(false);
        if (await downstream.ResolveCrProjectIdAsync(doc, finding.BaselineId, ct).ConfigureAwait(false) is not { } projectId)
            return ReqError.Validation("需求文件未關聯 PMS 專案，且此基準尚未成功推送工單，無法開立 CR。請先推送工單至 PMS。");
        var baseline = await db.Baselines.AsNoTracking().FirstOrDefaultAsync(b => b.Id == finding.BaselineId, ct).ConfigureAwait(false);
        if (baseline is null) return ReqError.NotFound("找不到比對的基準。");

        var title = Truncate($"[範疇變更] {FirstLine(finding.Excerpt)}", 200);
        var result = await changeRequests.CreateAsync(new ChangeRequestIntakeRequest(projectId, finding.Id, title,
            BuildDescription(doc, baseline, finding), CustomerInitiated: finding.SourceKind == ScopeSourceKind.Meeting, caller.UserId, caller.Name), ct).ConfigureAwait(false);
        if (result.Value is not { } cr)
            return new ReqError("REQ.CR_FAILED", result.StatusCode, "Change Request Failed", result.Error ?? "PMS 無法開立變更需求。");

        finding.Disposition = ScopeDisposition.CrCreated;
        finding.ChangeRequestId = cr.ChangeRequestId;
        finding.ChangeRequestNo = Truncate(cr.CrNo, 32);
        finding.UpdatedBy = caller.Name;
        finding.UpdatedAtUtc = clock.GetUtcNow();
        audit.Add(finding.RequirementDocId, RequirementAuditAction.CrAmend, caller.Name, caller.TraceId, beforeHash: baseline.Sha256Hash,
            detail: new { op = "scope_cr", finding_id = finding.Id, cr_id = cr.ChangeRequestId, cr_no = cr.CrNo, already_existed = cr.AlreadyExisted });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<ScopeFindingDto>.Success(ToDto(finding));
    }

    internal static string BuildDescription(RequirementDocument doc, RequirementBaseline baseline, ScopeCreepFinding f)
    {
        var sb = new StringBuilder();
        sb.Append("判讀：").Append(f.Verdict == ScopeVerdict.OutOfScope ? "基準明確排除的範圍" : "基準未涵蓋的新需求")
          .Append("（信心 ").Append(f.Confidence).AppendLine("/5）");
        sb.Append("來源：").AppendLine(f.SourceRef ?? f.SourceKind.ToString());
        sb.Append("原文：").AppendLine(Truncate(f.Excerpt, 600));
        if (!string.IsNullOrEmpty(f.MatchedItemCodes)) sb.Append("相關基準條目：").AppendLine(f.MatchedItemCodes);
        sb.Append("理由：").AppendLine(Truncate(f.Rationale, 600));
        sb.Append("需求基準：").Append(doc.DocumentNo).Append(" v").Append(baseline.BaselineVersion)
          .Append("　SHA-256 ").Append(baseline.Sha256Hash);
        return sb.ToString();
    }

    private async Task<(ScopeCreepFinding? Finding, ReqError? Error)> LoadPendingAsync(ReqCaller caller, Guid findingId, CancellationToken ct)
    {
        var finding = await db.ScopeFindings.FirstOrDefaultAsync(f => f.Id == findingId, ct).ConfigureAwait(false);
        if (finding is null) return (null, ReqError.NotFound());
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == finding.RequirementDocId, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return (null, ReqError.NotFound());
        if (!RequirementDocumentService.CanEdit(caller, doc)) return (null, ReqError.Forbidden("只有需求負責人可以處置範疇偵測結果。"));
        if (finding.Disposition != ScopeDisposition.Pending) return (null, ReqError.Conflict("REQ.FINDING_DISPOSED", "此偵測結果已處置。"));
        return (finding, null);
    }

    private async Task<ReqResult<ScopeCheckResultDto>> FailAsync(RequirementAiJob job, ReqError error)
    {
        job.Status = AiJobStatus.Failed;
        job.CompletedAtUtc = clock.GetUtcNow();
        job.Error = Truncate(error.Detail, 1000);
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return error;
    }

    internal static ScopeFindingDto ToDto(ScopeCreepFinding f) =>
        new(f.Id, f.RequirementDocId, f.BaselineId, f.SourceKind, f.SourceRef, f.Excerpt,
            string.IsNullOrEmpty(f.MatchedItemCodes) ? [] : f.MatchedItemCodes.Split(',', StringSplitOptions.RemoveEmptyEntries),
            f.Verdict, f.Confidence, f.Rationale, f.Disposition, f.ChangeRequestId, f.ChangeRequestNo, f.CreatedBy, f.CreatedAtUtc);

    private static string FirstLine(string s)
    {
        var line = s.Split('\n', 2)[0].Trim();
        return line.Length > 120 ? line[..120] + "…" : line;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
