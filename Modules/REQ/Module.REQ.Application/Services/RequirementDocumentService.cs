using Microsoft.EntityFrameworkCore;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 需求文件維護（草稿階段）：文件、六維度、條目、澄清題的 CRUD；每次異動與稽核同一次 SaveChanges。
/// 可見範圍：擁有者，或具全域檢視權（<see cref="ReqCaller.ViewAllProjects"/>，如審查者／管理者）。
/// 只有 <see cref="RequirementDocumentStatus.Draft"/> 可編輯；送審中、凍結後須走退回或重新開啟（新修訂版）。
/// </summary>
public sealed class RequirementDocumentService(REQDbContext db, ReqLinkService links, ReqAuditWriter audit, TimeProvider clock)
{
    public const int MaxPageSize = 100;
    public const int MaxClarificationsPerDocument = 300;

    // ============================== 查詢 ==============================

    public async Task<PagedList<DocumentListDto>> SearchAsync(ReqCaller caller, DocumentSearchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        var q = Visible(caller);
        if (request.Status is { } status) q = q.Where(d => d.Status == status);
        if (request.ProjectId is { } pid) q = q.Where(d => d.ProjectId == pid);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var k = request.Keyword.Trim();
            if (k.Length > 100) k = k[..100];
            q = q.Where(d => d.Title.Contains(k) || d.DocumentNo.Contains(k) || (d.CustomerName != null && d.CustomerName.Contains(k)));
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var page = Math.Max(1, request.PageNumber);
        var size = Math.Clamp(request.PageSize, 1, MaxPageSize);
        var rows = await q.OrderByDescending(d => d.CreatedAtUtc).ThenByDescending(d => d.DocumentNo)
            .Skip((page - 1) * size).Take(size)
            .Select(d => new DocumentListDto(
                d.Id, d.DocumentNo, d.Title, d.CustomerName, d.Status, d.CurrentRevision, d.DeploymentMode, d.ProjectId,
                d.Items.Count, d.Clarifications.Count(c => c.ResolutionStatus == ClarificationStatus.Open), d.ActiveBaselineId,
                d.CreatedBy, d.CreatedAtUtc, d.UpdatedAtUtc))
            .ToListAsync(ct).ConfigureAwait(false);
        return new PagedList<DocumentListDto>(rows, page, size, total);
    }

    public async Task<ReqResult<DocumentDto>> GetAsync(ReqCaller caller, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var doc = await db.Documents.AsNoTracking().AsSplitQuery()
            .Include(d => d.Items).Include(d => d.Clarifications)
            .FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !CanSee(caller, doc)) return ReqError.NotFound("需求文件不存在。");
        return ReqResult<DocumentDto>.Success(ToDto(doc));
    }

    public async Task<IReadOnlyList<AuditHistoryDto>> GetAuditAsync(ReqCaller caller, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!await Visible(caller).AnyAsync(d => d.Id == id, ct).ConfigureAwait(false)) return [];
        return await db.AuditHistories.AsNoTracking().Where(a => a.RequirementDocId == id)
            .OrderByDescending(a => a.Id).Take(500)
            .Select(a => new AuditHistoryDto(a.Id, a.Action, a.Actor, a.BeforeHash, a.AfterHash, a.SnapshotDiffJson, a.OccurredAtUtc))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public static IReadOnlyList<DimensionCatalogDto> GetCatalog() =>
        DimensionCatalog.Dimensions.Select(d => new DimensionCatalogDto(d.Key, d.Label, d.MultiSelect, d.Options)).ToList();

    // ============================== 文件 ==============================

    public async Task<ReqResult<DocumentDto>> CreateAsync(ReqCaller caller, CreateDocumentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (ValidateHeader(request.Title, request.CustomerName) is { } err) return ReqError.Validation(err);
        if (await links.ValidateAsync(caller, request.ProjectId, request.OpportunityId, ct).ConfigureAwait(false) is { } linkError) return linkError;

        var now = clock.GetUtcNow();
        var prefix = DocumentNumbering.Prefix(now.Year);
        var existing = await db.Documents.AsNoTracking().Where(d => d.DocumentNo.StartsWith(prefix))
            .Select(d => d.DocumentNo).ToListAsync(ct).ConfigureAwait(false);

        var doc = new RequirementDocument
        {
            Id = Guid.CreateVersion7(),
            DocumentNo = DocumentNumbering.Next(now.Year, existing),
            Title = request.Title.Trim(),
            CustomerName = NullIfEmpty(request.CustomerName),
            ProjectId = request.ProjectId,
            OpportunityId = request.OpportunityId,
            SourceMeetingId = request.SourceMeetingId,
            DataJson = ReqJson.WriteData(new RequirementDocumentData()),
            OwnerUserId = caller.UserId,
            CreatedBy = caller.Name,
            CreatedAtUtc = now
        };
        db.Documents.Add(doc);
        audit.Add(doc.Id, RequirementAuditAction.Create, caller.Name, caller.TraceId, detail: new { doc.DocumentNo, doc.Title });

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // 同年度流水號併發衝突（唯一索引）
            return ReqError.Conflict("REQ.DOCUMENT_NO_CONFLICT", "文件編號產生衝突，請再試一次。");
        }
        return await GetAsync(caller, doc.Id, ct).ConfigureAwait(false);
    }

    /// <summary>儲存草稿：表頭 + 六維度 + 摘要（整份覆寫，RowVersion 樂觀鎖）。</summary>
    public async Task<ReqResult<DocumentDto>> UpdateAsync(ReqCaller caller, Guid id, UpdateDocumentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (ValidateHeader(request.Title, request.CustomerName) is { } err) return ReqError.Validation(err);
        if (request.Dimensions is null) return ReqError.Validation("六大維度為必填。");
        if (DimensionRules.ValidateManual(request.Dimensions) is { } dimErr) return ReqError.Validation(dimErr);
        if ((request.Summary?.Length ?? 0) > 2000) return ReqError.Validation("需求摘要不得超過 2000 字。");
        if (!TryParseRowVersion(request.RowVersion, out var rowVersion)) return ReqError.Validation("RowVersion 格式不正確。");

        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        // 只檢查有變更的關聯：既有關聯的專案日後結案或成員異動，不應擋住草稿儲存
        if (await links.ValidateAsync(caller, request.ProjectId == doc.ProjectId ? null : request.ProjectId,
                request.OpportunityId == doc.OpportunityId ? null : request.OpportunityId, ct).ConfigureAwait(false) is { } linkError) return linkError;
        db.Entry(doc).Property(d => d.RowVersion).OriginalValue = rowVersion;

        var before = ReqJson.ReadData(doc.DataJson);
        var linksChanged = doc.ProjectId != request.ProjectId || doc.OpportunityId != request.OpportunityId;
        var data = new RequirementDocumentData { Dimensions = request.Dimensions, Summary = NullIfEmpty(request.Summary) };
        doc.Title = request.Title.Trim();
        doc.CustomerName = NullIfEmpty(request.CustomerName);
        doc.ProjectId = request.ProjectId;
        doc.OpportunityId = request.OpportunityId;
        doc.DataJson = ReqJson.WriteData(data);
        doc.DeploymentMode = DimensionRules.DeploymentMode(data.Dimensions);
        Touch(doc, caller);

        var changed = data.Dimensions.All().Where(d => before.Dimensions.Get(d.Key) != d.Value).Select(d => d.Key).ToList();
        audit.Add(doc.Id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId, detail: new { section = "header", changed_dimensions = changed, links_changed = linksChanged });
        return await SaveAndReloadAsync(caller, doc.Id, ct).ConfigureAwait(false);
    }

    public async Task<ReqResult<DocumentDto>> CancelAsync(ReqCaller caller, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        if (doc.ActiveBaselineId is not null) return ReqError.Conflict("REQ.HAS_BASELINE", "已有凍結基準的文件不可作廢。");
        doc.Status = RequirementDocumentStatus.Cancelled;
        Touch(doc, caller);
        audit.Add(doc.Id, RequirementAuditAction.Cancel, caller.Name, caller.TraceId);
        return await SaveAndReloadAsync(caller, doc.Id, ct).ConfigureAwait(false);
    }

    // ============================== 條目 ==============================

    public async Task<ReqResult<DocumentDto>> AddItemAsync(ReqCaller caller, Guid id, ItemInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(input);
        if (ItemRules.Validate(input) is { } err) return ReqError.Validation(err);

        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        var items = await db.Items.Where(i => i.RequirementDocId == id).ToListAsync(ct).ConfigureAwait(false);
        if (items.Count >= ItemRules.MaxItemsPerDocument) return ReqError.Unprocessable("REQ.TOO_MANY_ITEMS", $"條目數量已達上限 {ItemRules.MaxItemsPerDocument}。");

        var item = new RequirementItem
        {
            Id = Guid.CreateVersion7(),
            RequirementDocId = id,
            ItemCode = ItemRules.NextCode(input.Category, items.Select(i => i.ItemCode)),
            SortOrder = input.SortOrder ?? (items.Count == 0 ? 10 : items.Max(i => i.SortOrder) + 10),
            CreatedBy = caller.Name,
            CreatedAtUtc = clock.GetUtcNow()
        };
        Apply(item, input);
        db.Items.Add(item);
        Touch(doc, caller);
        audit.Add(id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId, detail: new { section = "item", op = "add", item.ItemCode });
        return await SaveAndReloadAsync(caller, id, ct).ConfigureAwait(false);
    }

    public async Task<ReqResult<DocumentDto>> UpdateItemAsync(ReqCaller caller, Guid id, Guid itemId, ItemInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(input);
        if (ItemRules.Validate(input) is { } err) return ReqError.Validation(err);

        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId && i.RequirementDocId == id, ct).ConfigureAwait(false);
        if (item is null) return ReqError.NotFound("條目不存在。");

        if (item.Category != input.Category)
        {
            // 分類變更 → 依新分類重新編號（FR-xxx → NFR-xxx）
            var codes = await db.Items.Where(i => i.RequirementDocId == id).Select(i => i.ItemCode).ToListAsync(ct).ConfigureAwait(false);
            item.ItemCode = ItemRules.NextCode(input.Category, codes);
        }
        Apply(item, input);
        if (input.SortOrder is { } so) item.SortOrder = so;
        Touch(doc, caller);
        audit.Add(id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId, detail: new { section = "item", op = "update", item.ItemCode });
        return await SaveAndReloadAsync(caller, id, ct).ConfigureAwait(false);
    }

    public async Task<ReqResult<DocumentDto>> DeleteItemAsync(ReqCaller caller, Guid id, Guid itemId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId && i.RequirementDocId == id, ct).ConfigureAwait(false);
        if (item is null) return ReqError.NotFound("條目不存在。");

        // 掛在此條目的澄清題一併移除（澄清題無意義獨立存在）
        var linked = await db.Clarifications.Where(c => c.RequirementItemId == itemId).ToListAsync(ct).ConfigureAwait(false);
        db.Clarifications.RemoveRange(linked);
        db.Items.Remove(item);
        Touch(doc, caller);
        audit.Add(id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId,
            detail: new { section = "item", op = "delete", item.ItemCode, removed_clarifications = linked.Count });
        return await SaveAndReloadAsync(caller, id, ct).ConfigureAwait(false);
    }

    // ============================== 澄清題 ==============================

    public async Task<ReqResult<DocumentDto>> AddClarificationAsync(ReqCaller caller, Guid id, ClarificationInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(input);
        if (ClarificationRules.Validate(input) is { } err) return ReqError.Validation(err);

        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        if (input.RequirementItemId is { } itemId && !await db.Items.AnyAsync(i => i.Id == itemId && i.RequirementDocId == id, ct).ConfigureAwait(false))
            return ReqError.Validation("指定的條目不屬於此文件。");
        var count = await db.Clarifications.CountAsync(c => c.RequirementDocId == id, ct).ConfigureAwait(false);
        if (count >= MaxClarificationsPerDocument) return ReqError.Unprocessable("REQ.TOO_MANY_CLARIFICATIONS", $"澄清題數量已達上限 {MaxClarificationsPerDocument}。");

        var c = new RequirementClarification
        {
            Id = Guid.CreateVersion7(),
            RequirementDocId = id,
            SortOrder = (count + 1) * 10,
            CreatedBy = caller.Name,
            CreatedAtUtc = clock.GetUtcNow()
        };
        Apply(c, input);
        db.Clarifications.Add(c);
        Touch(doc, caller);
        audit.Add(id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId, detail: new { section = "clarification", op = "add", target = c.TargetDimension });
        return await SaveAndReloadAsync(caller, id, ct).ConfigureAwait(false);
    }

    public async Task<ReqResult<DocumentDto>> UpdateClarificationAsync(ReqCaller caller, Guid id, Guid clarificationId, ClarificationInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(input);
        if (ClarificationRules.Validate(input) is { } err) return ReqError.Validation(err);

        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        var c = await db.Clarifications.FirstOrDefaultAsync(x => x.Id == clarificationId && x.RequirementDocId == id, ct).ConfigureAwait(false);
        if (c is null) return ReqError.NotFound("澄清題不存在。");
        if (input.RequirementItemId is { } itemId && !await db.Items.AnyAsync(i => i.Id == itemId && i.RequirementDocId == id, ct).ConfigureAwait(false))
            return ReqError.Validation("指定的條目不屬於此文件。");
        Apply(c, input);
        Touch(doc, caller);
        audit.Add(id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId, detail: new { section = "clarification", op = "update", target = c.TargetDimension });
        return await SaveAndReloadAsync(caller, id, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 回覆澄清題（選方案／文字回覆／以預設假設接受）。可同時調整所屬條目的模糊度（例如客戶已釐清 → 降為 1 或 2）。
    /// </summary>
    public async Task<ReqResult<DocumentDto>> AnswerClarificationAsync(ReqCaller caller, Guid id, Guid clarificationId, AnswerClarificationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (ClarificationRules.ValidateAnswer(request) is { } err) return ReqError.Validation(err);

        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        var c = await db.Clarifications.FirstOrDefaultAsync(x => x.Id == clarificationId && x.RequirementDocId == id, ct).ConfigureAwait(false);
        if (c is null) return ReqError.NotFound("澄清題不存在。");

        c.SelectedOption = request.SelectedOption;
        c.ClientReply = NullIfEmpty(request.ClientReply);
        c.ResolutionStatus = ClarificationRules.ResolveStatus(request);

        byte? newScore = null;
        if (request.NewAmbiguityScore is { } score && c.RequirementItemId is { } itemId)
        {
            var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId, ct).ConfigureAwait(false);
            if (item is not null) { item.AmbiguityScore = score; newScore = score; }
        }
        Touch(doc, caller);
        audit.Add(id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId, detail: new
        {
            section = "clarification", op = "answer", target = c.TargetDimension, option = c.SelectedOption,
            status = c.ResolutionStatus.ToString(), new_ambiguity = newScore
        });
        return await SaveAndReloadAsync(caller, id, ct).ConfigureAwait(false);
    }

    public async Task<ReqResult<DocumentDto>> DeleteClarificationAsync(ReqCaller caller, Guid id, Guid clarificationId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var (doc, error) = await LoadEditableAsync(caller, id, ct).ConfigureAwait(false);
        if (doc is null) return error ?? ReqError.NotFound();
        var c = await db.Clarifications.FirstOrDefaultAsync(x => x.Id == clarificationId && x.RequirementDocId == id, ct).ConfigureAwait(false);
        if (c is null) return ReqError.NotFound("澄清題不存在。");
        db.Clarifications.Remove(c);
        Touch(doc, caller);
        audit.Add(id, RequirementAuditAction.SaveDraft, caller.Name, caller.TraceId, detail: new { section = "clarification", op = "delete", target = c.TargetDimension });
        return await SaveAndReloadAsync(caller, id, ct).ConfigureAwait(false);
    }

    // ============================== 共用 ==============================

    /// <summary>可見範圍：擁有者、全域檢視權，或審查期間被指定的會簽人（ReviewersJson 內含其 UserId）。</summary>
    internal IQueryable<RequirementDocument> Visible(ReqCaller caller)
    {
        if (caller.ViewAllProjects) return db.Documents.AsNoTracking();
        var uid = caller.UserId;
        var token = uid.ToString("D");
        return db.Documents.AsNoTracking().Where(d => d.OwnerUserId == uid || (d.ReviewersJson != null && d.ReviewersJson.Contains(token)));
    }

    internal static bool CanSee(ReqCaller caller, RequirementDocument doc) =>
        caller.ViewAllProjects || doc.OwnerUserId == caller.UserId
        || RequirementReviewService.ReadReviewers(doc.ReviewersJson).ContainsValue(caller.UserId);

    /// <summary>可編輯：擁有者或全域權限者（會簽人只能看）。</summary>
    internal static bool CanEdit(ReqCaller caller, RequirementDocument doc) => caller.ViewAllProjects || doc.OwnerUserId == caller.UserId;

    /// <summary>載入可編輯（Draft）的文件；非擁有者即使可檢視也不可編輯（除非具全域權限）。</summary>
    internal async Task<(RequirementDocument? Doc, ReqError? Error)> LoadEditableAsync(ReqCaller caller, Guid id, CancellationToken ct)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null || !CanSee(caller, doc)) return (null, ReqError.NotFound("需求文件不存在。"));
        if (!CanEdit(caller, doc)) return (null, ReqError.Forbidden("只有建立者可以編輯此需求文件。"));
        return doc.Status switch
        {
            RequirementDocumentStatus.Draft => (doc, null),
            RequirementDocumentStatus.AiDrafting => (null, ReqError.Conflict("REQ.AI_RUNNING", "AI 正在產生草稿，完成後才能編輯。")),
            RequirementDocumentStatus.InReview => (null, ReqError.Conflict("REQ.IN_REVIEW", "文件審查中，請先撤回或等待退回後再編輯。")),
            RequirementDocumentStatus.Frozen => (null, ReqError.Conflict("REQ.FROZEN", "基準已凍結，請以「重新開啟」建立新修訂版。")),
            _ => (null, ReqError.Conflict("REQ.NOT_EDITABLE", "文件目前狀態不可編輯。"))
        };
    }

    private void Touch(RequirementDocument doc, ReqCaller caller)
    {
        doc.UpdatedBy = caller.Name;
        doc.UpdatedAtUtc = clock.GetUtcNow();
    }

    private async Task<ReqResult<DocumentDto>> SaveAndReloadAsync(ReqCaller caller, Guid id, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ReqError.Concurrency();
        }
        db.ChangeTracker.Clear();
        return await GetAsync(caller, id, ct).ConfigureAwait(false);
    }

    private void Apply(RequirementItem item, ItemInput input)
    {
        item.Category = input.Category;
        item.MoscowPriority = input.MoscowPriority;
        item.Title = input.Title.Trim();
        item.Description = input.Description.Trim();
        item.AmbiguityScore = input.AmbiguityScore;
        item.SourceRef = NullIfEmpty(input.SourceRef);
        item.OptimisticDays = input.OptimisticDays;
        item.MostLikelyDays = input.MostLikelyDays;
        item.PessimisticDays = input.PessimisticDays;
        item.UpdatedAtUtc = item.CreatedAtUtc == default ? null : clock.GetUtcNow();
    }

    private static void Apply(RequirementClarification c, ClarificationInput input)
    {
        c.RequirementItemId = input.TargetDimension == "item" ? input.RequirementItemId : null;
        c.TargetDimension = input.TargetDimension;
        c.QuestionText = input.QuestionText.Trim();
        c.ScenarioOptionsJson = ReqJson.WriteOptions(input.Options);
        c.DefaultQuoteAssumption = input.DefaultQuoteAssumption.Trim();
    }

    internal static DocumentDto ToDto(RequirementDocument doc)
    {
        var data = ReqJson.ReadData(doc.DataJson);
        var items = doc.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.ItemCode, StringComparer.Ordinal).ToList();
        var codeById = items.ToDictionary(i => i.Id, i => i.ItemCode);
        var clarifications = doc.Clarifications.OrderBy(c => c.SortOrder).ThenBy(c => c.CreatedAtUtc).ToList();
        var guard = ArchitectureGuardRules.Evaluate(data.Dimensions, items);
        var blockers = doc.Status == RequirementDocumentStatus.Draft ? ReviewRules.SubmitBlockers(data, items, clarifications, guard) : [];

        return new DocumentDto(
            doc.Id, doc.DocumentNo, doc.Title, doc.CustomerName, doc.ProjectId, doc.OpportunityId,
            doc.SourceMeetingId, doc.SourceFileId, doc.SourceFileName, doc.SchemaVersion, doc.DeploymentMode,
            doc.Status, doc.CurrentRevision, data.Dimensions, data.Summary,
            doc.ActiveBaselineId, doc.SubmittedHash, doc.WorkflowProcessId, doc.WorkflowProcessId is not null && doc.Status == RequirementDocumentStatus.InReview,
            items.Select(i => new ItemDto(i.Id, i.ItemCode, i.Category, i.MoscowPriority, i.Title, i.Description, i.AmbiguityScore,
                i.SourceRef, i.IsAiGenerated, i.SortOrder, i.OptimisticDays, i.MostLikelyDays, i.PessimisticDays, i.UpdatedAtUtc is not null)).ToList(),
            clarifications.Select(c => new ClarificationDto(c.Id, c.RequirementItemId,
                c.RequirementItemId is { } iid && codeById.TryGetValue(iid, out var code) ? code : null,
                c.TargetDimension, c.QuestionText, ReqJson.ReadOptions(c.ScenarioOptionsJson), c.DefaultQuoteAssumption,
                c.SelectedOption, c.ClientReply, c.ResolutionStatus, c.IsAiGenerated, c.SortOrder)).ToList(),
            guard, blockers, Convert.ToBase64String(doc.RowVersion),
            doc.CreatedBy, doc.CreatedAtUtc, doc.UpdatedBy, doc.UpdatedAtUtc);
    }

    private static string? ValidateHeader(string? title, string? customer)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 200) return "文件標題為必填且不得超過 200 字。";
        if ((customer?.Length ?? 0) > 200) return "客戶名稱不得超過 200 字。";
        return null;
    }

    internal static bool TryParseRowVersion(string? value, out byte[] rowVersion)
    {
        rowVersion = [];
        if (string.IsNullOrWhiteSpace(value)) return false;
        Span<byte> buffer = stackalloc byte[16];
        if (!Convert.TryFromBase64String(value, buffer, out var written) || written != 8) return false;
        rowVersion = buffer[..written].ToArray();
        return true;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
