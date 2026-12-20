using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.QTN.Application.Contracts;
using SGS.Modules.QTN.Application.Rules;
using SGS.Modules.QTN.Infrastructure.Entities;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.QTN.Application.Services;

/// <summary>
/// 凍結需求基準（SGS.Modules.REQ）→ 報價草稿：沿用 <see cref="CreateAsync"/> 的單號產生、計價模式預設值、條款／SLA／付款里程碑與 WBS 驗證，
/// 只建立草稿（v1.0、Draft），絕不送審。冪等標記 <c>[REQ:{BaselineId:N}]</c> 寫在報價內部備註（<see cref="QuoteVersion.Notes"/>）。
/// </summary>
public sealed partial class QuoteService
{
    /// <summary>報價內部備註欄位長度上限（對應 qtn.QuoteVersions.Notes nvarchar(2000)）。</summary>
    private const int NotesMaxLength = 2000;

    /// <summary>商業條款內容長度上限（對應 qtn.QuoteClauses.Body nvarchar(4000)）。</summary>
    private const int ClauseBodyMaxLength = 4000;

    internal const string RequirementAssumptionClauseCode = "REQ-ASSUMPTIONS";
    internal const string RequirementExclusionClauseCode = "REQ-EXCLUSIONS";

    /// <summary>需求基準冪等標記（寫入報價內部備註第一行）。</summary>
    public static string RequirementMarker(Guid baselineId) => $"[REQ:{baselineId:N}]";

    /// <summary>
    /// 依凍結需求基準建立報價草稿。權限沿用 <see cref="CreateAsync"/>：商機不存在或不可見 404、非商機業務 403、商機已結案或已有其他報價 409。
    /// 同一基準已建立過草稿（備註含冪等標記）時直接回傳既有版本（AlreadyExisted＝true），不重複建立。
    /// 工時配置以第一個啟用中的角色費率快照（不接受呼叫端指定成本／牌價），由 Tech Lead 於複核時調整角色。
    /// </summary>
    public async Task<QtnResult<RequirementQuoteResult>> CreateFromRequirementAsync(QtnCaller caller, RequirementQuoteRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);

        var invalid = ValidateRequirementRequest(request);
        if (invalid is not null) return QtnError.Validation(invalid);

        var o = await db.Opportunities.Include(x => x.Members).Include(x => x.Quotes).Include(x => x.Customer)
            .FirstOrDefaultAsync(x => x.Id == request.OpportunityId, ct).ConfigureAwait(false);
        if (o is null || !await access.CanViewAsync(o, caller.UserId, ct).ConfigureAwait(false)) return QtnError.NotFound("商機不存在。");
        if (!QtnAccess.Has(o, caller.UserId, OpportunityRole.Sales)) return QtnError.Forbidden("僅商機業務可建立報價。");

        // 冪等：同一基準在同一商機只建立一份草稿（衍生版本會複製備註，故取最早的版本）
        var marker = RequirementMarker(request.BaselineId);
        var existed = await FindRequirementQuoteAsync(o.Id, marker, ct).ConfigureAwait(false);
        if (existed is not null) return QtnResult<RequirementQuoteResult>.Success(existed with { AlreadyExisted = true });

        if (o.Status != OpportunityStatus.Open) return QtnError.Conflict("QTN.INVALID_TRANSITION", "商機已結案。");
        if (o.Quotes.Count > 0) return QtnError.Conflict("QTN.INVALID_TRANSITION", "此商機已有報價，請由既有版本衍生新版本。");

        var role = await db.RateRoles.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.SortOrder).ThenBy(r => r.Code)
            .Select(r => new { r.Id }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (role is null) return QtnError.Validation("尚未建立任何啟用中的角色費率，無法配置工時。");

        var ordered = OrderRequirementItems(request.Items, out var orderError);
        if (orderError is not null) return QtnError.Validation(orderError);
        var wbsInputs = ToWbsInputs(ordered, role.Id);

        var now = clock.GetUtcNow();
        var today = Workdays.TaipeiToday(now);

        for (var attempt = 1; attempt <= NumberRetries; attempt++)
        {
            var prefix = QuoteNumbering.QuotePrefix(o.PricingModel, today);
            var numbers = await db.QuoteVersions.AsNoTracking().Where(q => q.QuoteNo.StartsWith(prefix)).Select(q => q.QuoteNo).Distinct()
                .ToListAsync(ct).ConfigureAwait(false);

            var title = string.IsNullOrWhiteSpace(request.Title) ? o.Title : request.Title.Trim();
            var q = new QuoteVersion
            {
                Id = Guid.NewGuid(), OpportunityId = o.Id, QuoteNo = QuoteNumbering.NextQuoteNo(o.PricingModel, today, numbers),
                Major = 1, Minor = 0, VersionLabel = QuoteWorkflow.Label(1, 0, false), PricingModel = o.PricingModel,
                Title = title.Length > 200 ? title[..200] : title, Status = QuoteStatus.Draft,
                TaxRate = PricingCalculator.DefaultTaxRate, Notes = BuildRequirementNotes(request, marker), CreatedBy = caller.Name, CreatedAtUtc = now
            };
            ApplyModelDefaults(q, today);
            SeedClauses(q, o.IpBuyout, caller.Name, now);
            AppendRequirementClauses(q, request, caller.Name, now);
            SeedMilestones(q, caller.Name, now);

            // 沿用 WBS 整棵取代的驗證（鍵值、層數、名稱長度、三點工時 O ≤ M ≤ P）與費率快照
            var wbsError = await ReplaceWbsAsync(q, wbsInputs, caller.Name, now, ct).ConfigureAwait(false);
            if (wbsError is not null)
            {
                db.ChangeTracker.Clear();
                return QtnError.Validation(wbsError);
            }

            QuoteCalculator.Recalculate(q, o.IpBuyout);
            db.QuoteVersions.Add(q);
            AddLog(q, QuoteLogAction.Created, caller,
                string.Create(CultureInfo.InvariantCulture,
                    $"由需求基準 {Truncate(request.DocumentNo.Trim(), 50)} v{request.BaselineVersion} 建立報價草稿 {q.QuoteNo} {q.VersionLabel}（{ordered.Count} 項 WBS）"));
            o.UpdatedBy = caller.Name;
            o.UpdatedAtUtc = now;

            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                db.ChangeTracker.Clear();
                return QtnResult<RequirementQuoteResult>.Success(new RequirementQuoteResult(q.Id, q.QuoteNo, false));
            }
            catch (DbUpdateException) when (attempt < NumberRetries)
            {
                db.ChangeTracker.Clear();
                existed = await FindRequirementQuoteAsync(request.OpportunityId, marker, ct).ConfigureAwait(false);
                if (existed is not null) return QtnResult<RequirementQuoteResult>.Success(existed with { AlreadyExisted = true });
                o = await db.Opportunities.Include(x => x.Members).Include(x => x.Quotes).Include(x => x.Customer)
                    .FirstAsync(x => x.Id == request.OpportunityId, ct).ConfigureAwait(false);
                if (o.Quotes.Count > 0) return QtnError.Conflict("QTN.INVALID_TRANSITION", "此商機已有報價，請由既有版本衍生新版本。");
            }
        }

        return QtnError.Conflict("QTN.CONCURRENCY_CONFLICT", "報價單號產生衝突，請稍後再試。");
    }

    private async Task<RequirementQuoteResult?> FindRequirementQuoteAsync(Guid opportunityId, string marker, CancellationToken ct) =>
        await db.QuoteVersions.AsNoTracking()
            .Where(q => q.OpportunityId == opportunityId && q.Notes != null && q.Notes.Contains(marker))
            .OrderBy(q => q.Major).ThenBy(q => q.Minor).ThenBy(q => q.CreatedAtUtc)
            .Select(q => new RequirementQuoteResult(q.Id, q.QuoteNo, true))
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

    private static string? ValidateRequirementRequest(RequirementQuoteRequest r)
    {
        if (r.OpportunityId == Guid.Empty || r.BaselineId == Guid.Empty) return "商機與需求基準識別碼必填。";
        if (r.UserId == Guid.Empty) return "呼叫者識別碼必填。";
        if (string.IsNullOrWhiteSpace(r.DocumentNo)) return "需求文件編號必填。";
        if (string.IsNullOrWhiteSpace(r.BaselineSha256) || r.BaselineSha256.Trim().Length != 64 || !r.BaselineSha256.Trim().All(Uri.IsHexDigit))
            return "需求基準 SHA-256 格式不正確。";
        if (r.Items is null || r.Items.Count == 0) return "需求基準沒有任何報價項目。";
        if (r.Items.Count > MaxWbsItems) return $"WBS 項目最多 {MaxWbsItems} 項。";
        return null;
    }

    /// <summary>依 ParentKey 排成「上層先於下層」（WBS 驗證要求），保留同層原始順序；上層鍵不存在或成環時回傳錯誤。</summary>
    private static List<RequirementQuoteItem> OrderRequirementItems(IReadOnlyList<RequirementQuoteItem> items, out string? error)
    {
        error = null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in items)
        {
            if (string.IsNullOrWhiteSpace(i.Key) || !keys.Add(i.Key))
            {
                error = "WBS 節點鍵值重複或空白。";
                return [];
            }
        }

        if (items.FirstOrDefault(i => i.ParentKey is not null && !keys.Contains(i.ParentKey)) is { } orphan)
        {
            error = $"「{orphan.Name}」的上層節點不存在。";
            return [];
        }

        var children = items.Where(i => i.ParentKey is not null).ToLookup(i => i.ParentKey ?? string.Empty, StringComparer.Ordinal);
        var result = new List<RequirementQuoteItem>(items.Count);
        var queue = new Queue<RequirementQuoteItem>(items.Where(i => i.ParentKey is null));
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            result.Add(node);
            foreach (var child in children[node.Key]) queue.Enqueue(child);
        }

        if (result.Count != items.Count) error = "WBS 階層成環，無法建立。";
        return result;
    }

    /// <summary>
    /// 需求項目 → WBS 輸入：名稱／交付物截斷至欄位長度、需求條目代碼前置於交付物、Phase 依 <see cref="WbsPhase"/> 名稱對應（無法對應歸入開發）；
    /// 係數一律 1.0（需求已凍結）、第一階段。工時僅配置於葉節點（QTN 規則：有下層者不得配置工時）。
    /// </summary>
    private static List<WbsItemInput> ToWbsInputs(IReadOnlyList<RequirementQuoteItem> items, Guid rateRoleId)
    {
        var parents = items.Where(i => i.ParentKey is not null).Select(i => i.ParentKey ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        return items.Select(i =>
        {
            var name = string.IsNullOrWhiteSpace(i.Name) ? i.Key.Trim() : i.Name.Trim();
            var deliverable = string.IsNullOrWhiteSpace(i.RequirementItemCode)
                ? MasterDataService.Clean(i.Deliverable)
                : $"[{i.RequirementItemCode.Trim()}] {i.Deliverable?.Trim()}".TrimEnd();
            var isLeaf = !parents.Contains(i.Key);
            IReadOnlyList<AllocationInput>? allocations = isLeaf && (i.OptimisticDays != 0 || i.MostLikelyDays != 0 || i.PessimisticDays != 0)
                ? [new AllocationInput(rateRoleId, i.OptimisticDays, i.MostLikelyDays, i.PessimisticDays)]
                : null;
            return new WbsItemInput(i.Key, i.ParentKey, Truncate(name, 200), deliverable is null ? null : Truncate(deliverable, 1000),
                ParsePhase(i.Phase), 1, 1.0m, 1.0m, null, allocations);
        }).ToList();
    }

    private static WbsPhase ParsePhase(string? phase) =>
        !string.IsNullOrWhiteSpace(phase) && !phase.Trim().All(char.IsAsciiDigit)
        && Enum.TryParse<WbsPhase>(phase.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : WbsPhase.Development;

    /// <summary>內部備註：冪等標記、需求文件追溯（文件編號、基準版本、SHA-256）、報價假設與範圍外摘要（超出欄位長度時截斷）。</summary>
    private static string BuildRequirementNotes(RequirementQuoteRequest r, string marker)
    {
        var sb = new StringBuilder();
        sb.Append(marker).Append(" 需求基準 ").Append(Truncate(r.DocumentNo.Trim(), 50))
            .Append(" v").Append(r.BaselineVersion.ToString(CultureInfo.InvariantCulture))
            .Append(" SHA-256 ").Append(r.BaselineSha256.Trim().ToLowerInvariant()).Append('\n');
        AppendList(sb, "報價假設", r.Assumptions);
        AppendList(sb, "範圍外（不含）", r.OutOfScope);
        var text = sb.ToString().TrimEnd();
        return text.Length <= NotesMaxLength ? text : string.Concat(text.AsSpan(0, NotesMaxLength - 1), "…");
    }

    /// <summary>報價假設與範圍外項目另寫入對外商業條款（鎖定報價邊界），追溯需求文件編號與基準版本。</summary>
    private static void AppendRequirementClauses(QuoteVersion q, RequirementQuoteRequest r, string actor, DateTimeOffset now)
    {
        var order = q.Clauses.Select(c => c.SortOrder).DefaultIfEmpty(0).Max();
        var source = string.Create(CultureInfo.InvariantCulture, $"（依需求基準 {Truncate(r.DocumentNo.Trim(), 50)} v{r.BaselineVersion}）");
        foreach (var (code, title, lines) in new[]
                 {
                     (RequirementAssumptionClauseCode, "報價假設", r.Assumptions),
                     (RequirementExclusionClauseCode, "範圍外項目（不含於本報價）", r.OutOfScope)
                 })
        {
            var items = (lines ?? []).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList();
            if (items.Count == 0) continue;
            var body = new StringBuilder(source).Append('\n');
            var n = 0;
            foreach (var line in items) body.Append(++n).Append(". ").Append(line).Append('\n');
            var text = body.ToString().TrimEnd();
            q.Clauses.Add(new QuoteClause
            {
                Id = Guid.NewGuid(), QuoteVersionId = q.Id, SortOrder = ++order, Code = code, Title = title,
                Body = text.Length <= ClauseBodyMaxLength ? text : string.Concat(text.AsSpan(0, ClauseBodyMaxLength - 1), "…"),
                CreatedBy = actor, CreatedAtUtc = now
            });
        }
    }

    private static void AppendList(StringBuilder sb, string heading, IReadOnlyList<string>? lines)
    {
        var items = (lines ?? []).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList();
        if (items.Count == 0) return;
        sb.Append(heading).Append('：').Append('\n');
        var n = 0;
        foreach (var line in items) sb.Append(++n).Append(". ").Append(line).Append('\n');
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
