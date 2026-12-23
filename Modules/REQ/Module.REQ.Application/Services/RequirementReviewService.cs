using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 審查與基準治理：送審（鎖定內容雜湊）→ 三方會簽（WFL 或內建 Maker-Checker）→ 交易內重算雜湊後凍結為不可變基準 → 驗章／重新開啟。
/// <para>防 TOCTOU：送審時記錄 SHA-256；凍結時於 UPDLOCK 交易內重算，不符即退回草稿。凍結冪等：同一內容雜湊不會產生第二個基準。</para>
/// </summary>
public sealed class RequirementReviewService(
    REQDbContext db,
    ReqAuditWriter audit,
    IWorkflowLauncher launcher,
    IWorkflowGovernanceSettings governance,
    TimeProvider clock)
{
    public const string WorkflowDefinitionKey = "req.baseline.approval";
    public const string WorkflowModule = WorkflowModuleKeys.Req;

    /// <summary>WFL 關卡節點代碼 → 會簽角色。</summary>
    public static readonly IReadOnlyDictionary<string, SignoffRole> NodeRoles = new Dictionary<string, SignoffRole>
    {
        ["pm"] = SignoffRole.ProjectManager,
        ["arch"] = SignoffRole.Architect,
        ["eng"] = SignoffRole.Engineering
    };

    // ============================== 送審 ==============================

    public async Task<ReqResult<ReviewStatusDto>> SubmitAsync(ReqCaller caller, Guid id, SubmitReviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (!RequirementDocumentService.TryParseRowVersion(request.RowVersion, out var rowVersion)) return ReqError.Validation("RowVersion 格式不正確。");

        var reviewers = new Dictionary<string, Guid>();
        if (request.ProjectManagerUserId is { } pm) reviewers[nameof(SignoffRole.ProjectManager)] = pm;
        if (request.ArchitectUserId is { } arch) reviewers[nameof(SignoffRole.Architect)] = arch;
        if (request.EngineeringUserId is { } eng) reviewers[nameof(SignoffRole.Engineering)] = eng;
        if (reviewers.Values.Any(v => v == Guid.Empty)) return ReqError.Validation("會簽人不正確。");
        if (reviewers.Values.Distinct().Count() != reviewers.Count) return ReqError.Validation("三位會簽人必須是不同的人（同一人不得兼簽）。");
        if (reviewers.Values.Contains(caller.UserId)) return ReqError.Validation("送審人不得擔任會簽人（Maker-Checker）。");

        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        if (!RequirementDocumentService.CanEdit(caller, doc)) return ReqError.Forbidden("只有建立者可以送審。");
        if (doc.Status != RequirementDocumentStatus.Draft) return ReqError.Conflict("REQ.NOT_DRAFT", "只有草稿可以送審。");
        db.Entry(doc).Property(d => d.RowVersion).OriginalValue = rowVersion;

        var items = await db.Items.AsNoTracking().Where(i => i.RequirementDocId == id).ToListAsync(ct).ConfigureAwait(false);
        var clarifications = await db.Clarifications.AsNoTracking().Where(c => c.RequirementDocId == id).ToListAsync(ct).ConfigureAwait(false);
        var data = ReqJson.ReadData(doc.DataJson);
        var guard = ArchitectureGuardRules.Evaluate(data.Dimensions, items);
        var blockers = ReviewRules.SubmitBlockers(data, items, clarifications, guard);
        if (blockers.Count > 0) return ReqError.Unprocessable("REQ.SUBMIT_BLOCKED", string.Join("\n", blockers));

        var useWorkflow = await UseWorkflowAsync(ct).ConfigureAwait(false);
        if (useWorkflow && reviewers.Count != 3) return ReqError.Validation("工作流程會簽須指定 PM、架構師與研發代表三位會簽人。");

        var (_, hash) = BaselinePayload.Hash(doc, items, clarifications);
        var now = clock.GetUtcNow();
        doc.SubmittedHash = hash;
        doc.SubmittedRevision = doc.CurrentRevision;
        doc.SubmittedByUserId = caller.UserId;
        doc.SubmittedAtUtc = now;
        doc.ReviewersJson = reviewers.Count == 0 ? null : JsonSerializer.Serialize(reviewers);
        doc.WorkflowProcessId = null;
        doc.Status = RequirementDocumentStatus.InReview;
        doc.UpdatedBy = caller.Name;
        doc.UpdatedAtUtc = now;

        if (useWorkflow)
        {
            var started = await launcher.StartAsync(new WorkflowStartRequest
            {
                DefinitionKey = WorkflowDefinitionKey,
                BusinessModule = WorkflowModule,
                BusinessKey = id.ToString("N"),
                Title = $"需求基準會簽：{doc.DocumentNo}「{Truncate(doc.Title, 120)}」",
                InitiatorUserId = caller.UserId.ToString(),
                InitiatorName = caller.Name,
                BusinessUrl = $"/sgs.modules.req/documents/{id}",
                Variables = new Dictionary<string, object?>
                {
                    ["businessType"] = WorkflowModule,
                    ["documentNo"] = doc.DocumentNo,
                    ["contentHash"] = hash,
                    ["deploymentMode"] = doc.DeploymentMode,
                    ["pmApprovers"] = new[] { reviewers[nameof(SignoffRole.ProjectManager)].ToString() },
                    ["architectApprovers"] = new[] { reviewers[nameof(SignoffRole.Architect)].ToString() },
                    ["engineeringApprovers"] = new[] { reviewers[nameof(SignoffRole.Engineering)].ToString() }
                }
            }, ct).ConfigureAwait(false);
            if (!started.Started || started.ProcessId is not { } processId)
                return ReqError.Unavailable($"工作流程起單失敗：{started.Error}", "REQ.WORKFLOW_START_FAILED");
            doc.WorkflowProcessId = processId;
        }

        audit.Add(id, RequirementAuditAction.SubmitReview, caller.Name, caller.TraceId, afterHash: hash,
            detail: new { revision = doc.CurrentRevision, channel = useWorkflow ? "workflow" : "builtin", reviewers = reviewers.Keys, items = items.Count });
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (doc.WorkflowProcessId is not null)
                await launcher.WithdrawAsync(WorkflowModule, id.ToString("N"), caller.UserId.ToString(), "送審存檔衝突，自動抽單", CancellationToken.None).ConfigureAwait(false);
            return ReqError.Concurrency();
        }
        return await GetStatusAsync(caller, id, ct).ConfigureAwait(false);
    }

    /// <summary>撤回送審（送審人或具全域權限者）：回到草稿；走工作流程時一併抽單。</summary>
    public async Task<ReqResult<ReviewStatusDto>> WithdrawAsync(ReqCaller caller, Guid id, WithdrawRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Reason?.Length ?? 0) > 500) return ReqError.Validation("撤回原因不得超過 500 字。");
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        if (doc.Status != RequirementDocumentStatus.InReview) return ReqError.Conflict("REQ.NOT_IN_REVIEW", "文件不在審查中。");
        if (doc.SubmittedByUserId != caller.UserId && !caller.ViewAllProjects) return ReqError.Forbidden("只有送審人可以撤回。");

        if (doc.WorkflowProcessId is not null && launcher.IsAvailable)
            await launcher.WithdrawAsync(WorkflowModule, id.ToString("N"), caller.UserId.ToString(), request.Reason, ct).ConfigureAwait(false);

        var hash = doc.SubmittedHash;
        await ClearRoundSignoffsAsync(doc, ct).ConfigureAwait(false);
        ResetToDraft(doc, caller.Name);
        audit.Add(id, RequirementAuditAction.Withdraw, caller.Name, caller.TraceId, beforeHash: hash, detail: new { reason = request.Reason });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return await GetStatusAsync(caller, id, ct).ConfigureAwait(false);
    }

    // ============================== 內建會簽 ==============================

    /// <summary>
    /// 內建會簽（未走工作流程時）：職責分離（送審人不得簽、一人一角色、指定會簽人才可簽該角色）；
    /// 駁回即退回草稿；三角色皆核准即凍結。
    /// </summary>
    public async Task<ReqResult<ReviewStatusDto>> SignAsync(ReqCaller caller, Guid id, SignoffRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Role) || !Enum.IsDefined(request.Decision)) return ReqError.Validation("簽核角色或決議不正確。");
        if ((request.Comment?.Length ?? 0) > 1000) return ReqError.Validation("簽核意見不得超過 1000 字。");
        if (request.Decision == SignoffDecision.Reject && string.IsNullOrWhiteSpace(request.Comment)) return ReqError.Validation("駁回須填寫原因。");

        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !CanReview(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        if (doc.Status != RequirementDocumentStatus.InReview || doc.SubmittedHash is not { } submittedHash)
            return ReqError.Conflict("REQ.NOT_IN_REVIEW", "文件不在審查中。");
        if (doc.WorkflowProcessId is not null) return ReqError.Conflict("REQ.IN_WORKFLOW", "此文件以工作流程會簽，請至待辦清單簽核。");
        if (!string.Equals(request.ContentHash, submittedHash, StringComparison.OrdinalIgnoreCase))
            return ReqError.Conflict("REQ.HASH_CHANGED", "送審內容已變更，請重新載入後再簽。");

        var reviewers = ReadReviewers(doc.ReviewersJson);
        if (reviewers.TryGetValue(request.Role.ToString(), out var designated) && designated != caller.UserId)
            return ReqError.Forbidden("此角色已指定其他會簽人。", "REQ.NOT_DESIGNATED");

        var signoffs = await db.Signoffs.Where(s => s.RequirementDocId == id && s.ContentHash == submittedHash).ToListAsync(ct).ConfigureAwait(false);
        if (ReviewRules.CanSign(caller.UserId, doc.SubmittedByUserId, request.Role, signoffs) is { } sod)
            return ReqError.Forbidden(sod, "REQ.SEGREGATION_OF_DUTIES");

        var now = clock.GetUtcNow();
        var signoff = new RequirementSignoff
        {
            Id = Guid.CreateVersion7(), RequirementDocId = id, ContentHash = submittedHash, Role = request.Role, Decision = request.Decision,
            UserId = caller.UserId, UserName = Truncate(caller.Name, 100), Comment = request.Comment?.Trim(), SignedAtUtc = now
        };
        if (request.Decision == SignoffDecision.Reject)
        {
            // 駁回結束本輪：本輪簽核紀錄清除（決議已寫入稽核軌跡），重新送審時重新會簽
            db.Signoffs.RemoveRange(signoffs);
            ResetToDraft(doc, caller.Name);
            audit.Add(id, RequirementAuditAction.Reject, caller.Name, caller.TraceId, beforeHash: submittedHash,
                detail: new { role = request.Role.ToString(), comment = request.Comment, channel = "builtin", signed_by = signoffs.Select(x => x.Role.ToString()) });
            await SaveSignoffAsync(ct).ConfigureAwait(false);
            return await GetStatusAsync(caller, id, ct).ConfigureAwait(false);
        }

        db.Signoffs.Add(signoff);
        signoffs.Add(signoff);
        audit.Add(id, RequirementAuditAction.Signoff, caller.Name, caller.TraceId, afterHash: submittedHash, detail: new { role = request.Role.ToString(), channel = "builtin" });
        if (await SaveSignoffAsync(ct).ConfigureAwait(false) is { } saveError) return saveError;

        if (ReviewRules.AllApproved(signoffs))
        {
            var approvals = signoffs.Select(s => new BaselineApproval(s.Role.ToString(), s.UserId.ToString(), s.UserName, s.Comment, s.SignedAtUtc, "builtin")).ToList();
            var frozen = await FreezeAsync(id, submittedHash, null, approvals, caller.Name, caller.TraceId, ct).ConfigureAwait(false);
            if (!frozen.IsSuccess) return frozen.Error ?? ReqError.NotFound();
        }
        return await GetStatusAsync(caller, id, ct).ConfigureAwait(false);
    }

    // ============================== 工作流程回呼 ==============================

    /// <summary>WFL 核准 → 凍結；駁回 → 退回草稿。只處理與文件目前流程一致的事件（重送／過期事件忽略）。</summary>
    public async Task<ReqResult<bool>> CompleteFromWorkflowAsync(WorkflowCompletedEvent completed, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!Guid.TryParseExact(completed.BusinessKey, "N", out var id)) return ReqResult<bool>.Success(false);
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || doc.WorkflowProcessId != completed.ProcessId || doc.SubmittedHash is not { } hash)
            return ReqResult<bool>.Success(false); // 已處理、已撤回或過期事件
        var actor = completed.DecidedByName ?? completed.DecidedByUserId ?? "工作流程";

        switch (completed.Outcome)
        {
            case WorkflowOutcome.Approved:
            {
                if (doc.Status == RequirementDocumentStatus.Frozen) return ReqResult<bool>.Success(false);
                var approvals = (completed.Steps ?? [])
                    .Where(s => s.Result == WorkflowStepResult.Approved && NodeRoles.ContainsKey(s.NodeId))
                    .Select(s => new BaselineApproval(NodeRoles[s.NodeId].ToString(), s.DecidedByUserId ?? string.Empty, s.DecidedByName ?? string.Empty,
                        s.Comment, s.DecidedAtUtc, "workflow"))
                    .ToList();
                var frozen = await FreezeAsync(id, hash, completed.ProcessId, approvals, actor, null, ct).ConfigureAwait(false);
                return frozen.IsSuccess || frozen.Error?.Code == "REQ.HASH_MISMATCH"
                    ? ReqResult<bool>.Success(frozen.IsSuccess)
                    : frozen.Error ?? ReqError.NotFound();
            }
            case WorkflowOutcome.Rejected:
            {
                var tracked = await db.Documents.FirstAsync(d => d.Id == id, ct).ConfigureAwait(false);
                if (tracked.Status != RequirementDocumentStatus.InReview) return ReqResult<bool>.Success(false);
                await ClearRoundSignoffsAsync(tracked, ct).ConfigureAwait(false);
                ResetToDraft(tracked, actor);
                var rejectedStep = completed.Steps?.LastOrDefault(s => s.Result == WorkflowStepResult.Rejected);
                audit.Add(id, RequirementAuditAction.Reject, actor, null, beforeHash: hash, detail: new
                {
                    channel = "workflow", process_id = completed.ProcessId, node = rejectedStep?.NodeId, comment = completed.FinalComment
                });
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return ReqResult<bool>.Success(true);
            }
            default:
                return ReqResult<bool>.Success(false);
        }
    }

    // ============================== 凍結 ==============================

    /// <summary>
    /// 交易內凍結：UPDLOCK 鎖文件 → 重算雜湊比對送審雜湊（不符則退回草稿並記稽核）→ 寫不可變基準 → 文件 Frozen。
    /// 同一內容雜湊已有基準時直接沿用（冪等）。
    /// </summary>
    internal async Task<ReqResult<Guid>> FreezeAsync(Guid id, string expectedHash, Guid? processId, IReadOnlyList<BaselineApproval> approvals,
        string actor, string? traceId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false); // SQL Server 預設 READ COMMITTED
        if (db.Database.ProviderName?.Contains("SqlServer", StringComparison.Ordinal) == true)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [Id] FROM [req].[RequirementDocuments] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}", ct).ConfigureAwait(false);
        }

        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null) return ReqError.NotFound("需求文件不存在。");
        var existing = await db.Baselines.AsNoTracking().FirstOrDefaultAsync(b => b.RequirementDocId == id && b.Sha256Hash == expectedHash, ct).ConfigureAwait(false);
        if (doc.Status == RequirementDocumentStatus.Frozen && existing is not null && doc.ActiveBaselineId == existing.Id)
            return ReqResult<Guid>.Success(existing.Id);
        if (doc.Status != RequirementDocumentStatus.InReview || doc.SubmittedHash != expectedHash)
            return ReqError.Conflict("REQ.NOT_IN_REVIEW", "文件已不在此次送審狀態。");

        var items = await db.Items.AsNoTracking().Where(i => i.RequirementDocId == id).ToListAsync(ct).ConfigureAwait(false);
        var clarifications = await db.Clarifications.AsNoTracking().Where(c => c.RequirementDocId == id).ToListAsync(ct).ConfigureAwait(false);
        var (canonical, hash) = BaselinePayload.Hash(doc, items, clarifications);
        var now = clock.GetUtcNow();
        var previous = doc.ActiveBaselineId is { } prevId
            ? await db.Baselines.AsNoTracking().Where(b => b.Id == prevId).Select(b => b.Sha256Hash).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;

        if (hash != expectedHash)
        {
            // 送審後內容遭異動（理論上 InReview 不可編輯；此處為縱深防禦）
            await ClearRoundSignoffsAsync(doc, ct).ConfigureAwait(false);
            ResetToDraft(doc, actor);
            audit.Add(id, RequirementAuditAction.Reject, actor, traceId, beforeHash: expectedHash, afterHash: hash, detail: new { reason = "hash_mismatch", process_id = processId });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return ReqError.Conflict("REQ.HASH_MISMATCH", "送審後內容已被修改，雜湊不符，已退回草稿。");
        }

        Guid baselineId;
        if (existing is not null)
        {
            // 重新開啟後未改內容又送審：沿用原基準，不產生重複雜湊
            baselineId = existing.Id;
        }
        else
        {
            var version = await db.Baselines.Where(b => b.RequirementDocId == id).Select(b => (int?)b.BaselineVersion).MaxAsync(ct).ConfigureAwait(false) ?? 0;
            var baseline = new RequirementBaseline
            {
                Id = Guid.CreateVersion7(), RequirementDocId = id, BaselineVersion = version + 1, DocumentRevision = doc.CurrentRevision,
                WorkflowProcessId = processId, CanonicalPayloadJson = canonical, Sha256Hash = hash,
                ApprovalsJson = JsonSerializer.Serialize(approvals, ReqJson.Options), FrozenBy = Truncate(actor, 100), FrozenAtUtc = now,
                SupersedesBaselineId = doc.ActiveBaselineId
            };
            db.Baselines.Add(baseline);
            baselineId = baseline.Id;
            // 同一交易寫入向量同步 Outbox；未啟用 AnythingLLM 時由投遞端標記 Disabled
            db.OutboxMessages.Add(new SGSFramework.Core.Abstractions.Outbox.OutboxMessage
            {
                CorrelationId = baseline.Id.ToString("D"), CausationId = "Freeze", Type = ReqOutboxDispatcher.VectorSyncEventType,
                Content = JsonSerializer.Serialize(new VectorSyncMessage(baseline.Id), ReqJson.Options), OccurredOnUtc = now.UtcDateTime
            });
        }

        doc.Status = RequirementDocumentStatus.Frozen;
        doc.ActiveBaselineId = baselineId;
        doc.UpdatedBy = actor;
        doc.UpdatedAtUtc = now;
        audit.Add(id, RequirementAuditAction.Freeze, actor, traceId, beforeHash: previous, afterHash: hash, detail: new
        {
            baseline_id = baselineId, revision = doc.CurrentRevision, process_id = processId, approvals = approvals.Select(a => a.Role), reused = existing is not null
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return ReqResult<Guid>.Success(baselineId);
    }

    /// <summary>重新開啟已凍結文件：修訂版 +1 回到草稿；既有基準保持不變，直到新版本凍結取代。</summary>
    public async Task<ReqResult<ReviewStatusDto>> ReopenAsync(ReqCaller caller, Guid id, WithdrawRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500) return ReqError.Validation("請填寫重新開啟原因（500 字內）。");
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !RequirementDocumentService.CanSee(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        if (!RequirementDocumentService.CanEdit(caller, doc)) return ReqError.Forbidden("只有建立者可以重新開啟。");
        if (doc.Status != RequirementDocumentStatus.Frozen) return ReqError.Conflict("REQ.NOT_FROZEN", "只有已凍結的文件可以重新開啟。");

        var hash = doc.SubmittedHash;
        doc.CurrentRevision++;
        // 上一輪會簽已保存在基準 ApprovalsJson，清除以便新修訂版（即使內容未變）重新會簽
        await ClearRoundSignoffsAsync(doc, ct).ConfigureAwait(false);
        ResetToDraft(doc, caller.Name);
        audit.Add(id, RequirementAuditAction.Reopen, caller.Name, caller.TraceId, beforeHash: hash, detail: new { revision = doc.CurrentRevision, reason = request.Reason.Trim() });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return await GetStatusAsync(caller, id, ct).ConfigureAwait(false);
    }

    // ============================== 查詢與驗章 ==============================

    public async Task<ReqResult<ReviewStatusDto>> GetStatusAsync(ReqCaller caller, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        db.ChangeTracker.Clear();
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !CanReview(caller, doc)) return ReqError.NotFound("需求文件不存在。");

        string? current = null;
        // 凍結後同樣重算：讓「目前內容」與基準雜湊持續可比對，繞過系統直接改資料庫時會顯示不一致
        if (doc.Status is RequirementDocumentStatus.InReview or RequirementDocumentStatus.Draft or RequirementDocumentStatus.Frozen)
        {
            var items = await db.Items.AsNoTracking().Where(i => i.RequirementDocId == id).ToListAsync(ct).ConfigureAwait(false);
            var clarifications = await db.Clarifications.AsNoTracking().Where(c => c.RequirementDocId == id).ToListAsync(ct).ConfigureAwait(false);
            current = BaselinePayload.Hash(doc, items, clarifications).Sha256;
        }
        var signoffs = doc.SubmittedHash is { } h
            ? await db.Signoffs.AsNoTracking().Where(s => s.RequirementDocId == id && s.ContentHash == h).OrderBy(s => s.SignedAtUtc).ToListAsync(ct).ConfigureAwait(false)
            : [];
        var pending = doc.Status == RequirementDocumentStatus.InReview
            ? ReviewRules.RequiredRoles.Where(r => !signoffs.Any(s => s.Role == r && s.Decision == SignoffDecision.Approve)).ToList()
            : [];
        return ReqResult<ReviewStatusDto>.Success(new ReviewStatusDto(
            id, doc.Status, doc.SubmittedHash, current, doc.SubmittedHash is not null && current == doc.SubmittedHash, doc.WorkflowProcessId,
            ReadReviewers(doc.ReviewersJson),
            signoffs.Select(s => new SignoffDto(s.Role, s.Decision, s.UserName, s.Comment, s.SignedAtUtc, s.ContentHash)).ToList(), pending));
    }

    public async Task<IReadOnlyList<BaselineListDto>> ListBaselinesAsync(ReqCaller caller, Guid documentId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct).ConfigureAwait(false);
        if (doc is null || !CanReview(caller, doc)) return [];
        var rows = await db.Baselines.AsNoTracking().Where(b => b.RequirementDocId == documentId)
            .OrderByDescending(b => b.BaselineVersion).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(b => ToListDto(b, doc.ActiveBaselineId)).ToList();
    }

    public async Task<ReqResult<BaselineDto>> GetBaselineAsync(ReqCaller caller, Guid baselineId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var b = await db.Baselines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == baselineId, ct).ConfigureAwait(false);
        if (b is null) return ReqError.NotFound("基準不存在。");
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == b.RequirementDocId, ct).ConfigureAwait(false);
        if (doc is null || !CanReview(caller, doc)) return ReqError.NotFound("基準不存在。");
        return ReqResult<BaselineDto>.Success(new BaselineDto(ToListDto(b, doc.ActiveBaselineId), doc.DocumentNo, doc.Title, b.CanonicalPayloadJson, b.ApprovalsJson));
    }

    /// <summary>驗章：重算保存內容的 SHA-256，並確認內容仍為 Canonical 形式（未被以等價但不同的 JSON 取代）。</summary>
    public async Task<ReqResult<VerifyResultDto>> VerifyAsync(ReqCaller caller, Guid baselineId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var b = await db.Baselines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == baselineId, ct).ConfigureAwait(false);
        if (b is null) return ReqError.NotFound("基準不存在。");
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == b.RequirementDocId, ct).ConfigureAwait(false);
        if (doc is null || !CanReview(caller, doc)) return ReqError.NotFound("基準不存在。");

        var computed = CanonicalJson.Sha256(b.CanonicalPayloadJson);
        bool canonicalOk;
        try
        {
            canonicalOk = CanonicalJson.Canonicalize(b.CanonicalPayloadJson) == b.CanonicalPayloadJson;
        }
        catch (JsonException)
        {
            canonicalOk = false;
        }
        var valid = canonicalOk && string.Equals(computed, b.Sha256Hash.Trim(), StringComparison.Ordinal);
        var now = clock.GetUtcNow();
        audit.Add(b.RequirementDocId, RequirementAuditAction.VerifyHash, caller.Name, caller.TraceId, afterHash: computed,
            detail: new { baseline_id = b.Id, version = b.BaselineVersion, valid, canonical = canonicalOk });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ReqResult<VerifyResultDto>.Success(new VerifyResultDto(b.Id, valid, b.Sha256Hash.Trim(), computed, canonicalOk, now));
    }

    // ============================== 共用 ==============================

    /// <summary>審查可見：擁有者、全域檢視權，或被指定為會簽人。</summary>
    internal static bool CanReview(ReqCaller caller, RequirementDocument doc) => RequirementDocumentService.CanSee(caller, doc);

    internal static Dictionary<string, Guid> ReadReviewers(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Guid>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<bool> UseWorkflowAsync(CancellationToken ct) =>
        launcher.IsAvailable
        && await governance.IsWorkflowEnabledAsync(WorkflowModule, ct).ConfigureAwait(false)
        && await launcher.HasPublishedDefinitionAsync(WorkflowDefinitionKey, ct).ConfigureAwait(false);

    /// <summary>本輪送審結束（撤回／駁回／雜湊不符／重新開啟）：清除本輪簽核，避免同內容重送時被唯一鍵擋下。凍結後的簽核另存於基準 ApprovalsJson。</summary>
    private async Task ClearRoundSignoffsAsync(RequirementDocument doc, CancellationToken ct)
    {
        if (doc.SubmittedHash is not { } hash) return;
        var round = await db.Signoffs.Where(s => s.RequirementDocId == doc.Id && s.ContentHash == hash).ToListAsync(ct).ConfigureAwait(false);
        db.Signoffs.RemoveRange(round);
    }

    private void ResetToDraft(RequirementDocument doc, string actor)
    {
        doc.Status = RequirementDocumentStatus.Draft;
        doc.SubmittedHash = null;
        doc.SubmittedRevision = null;
        doc.SubmittedByUserId = null;
        doc.SubmittedAtUtc = null;
        doc.WorkflowProcessId = null;
        doc.ReviewersJson = null;
        doc.UpdatedBy = actor;
        doc.UpdatedAtUtc = clock.GetUtcNow();
    }

    private async Task<ReqError?> SaveSignoffAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateException)
        {
            // (Doc, ContentHash, Role) 唯一索引：同角色併發簽核只會成功一次
            db.ChangeTracker.Clear();
            return ReqError.Conflict("REQ.ALREADY_SIGNED", "此角色已由他人完成簽核。");
        }
    }

    private static BaselineListDto ToListDto(RequirementBaseline b, Guid? activeId) => new(
        b.Id, b.RequirementDocId, b.BaselineVersion, b.DocumentRevision, b.Sha256Hash.Trim(), b.FrozenBy, b.FrozenAtUtc,
        b.SupersedesBaselineId, b.Id == activeId, b.VectorSyncStatus, b.AttachmentPdfFileId);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>工作流程結案處理器（BusinessModule = REQ）：由 WFL Outbox 投遞；失敗丟出例外讓 Outbox 重試。</summary>
public sealed class ReqWorkflowCompletionHandler(RequirementReviewService reviews) : IWorkflowCompletionHandler
{
    public string BusinessModule => RequirementReviewService.WorkflowModule;

    public async Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default)
    {
        var result = await reviews.CompleteFromWorkflowAsync(completed, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"REQ 工作流程結案處理失敗：{result.Error?.Code} {result.Error?.Detail}");
    }
}
