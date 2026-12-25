using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>
/// 稽核指派：指定使用者於起訖期間內對某區域實驗室執行稽核職責。
/// 稽核權限 = 稽核角色（全域權限）＋ 稽核指派；指派本身不授予權限，權限來自稽核角色。
/// </summary>
/// <param name="Id">稽核指派識別鍵</param>
/// <param name="UserId">稽核員使用者識別鍵（GUID 字串）</param>
/// <param name="UserName">稽核員登入帳號</param>
/// <param name="FullName">稽核員姓名；可能為空</param>
/// <param name="TenantLabId">受稽核的區域實驗室識別鍵</param>
/// <param name="LabName">受稽核的區域實驗室名稱（查無組織時為識別鍵前 8 碼）</param>
/// <param name="EffectiveFrom">生效起始時間（含）</param>
/// <param name="EffectiveTo">生效迄止時間（含）</param>
/// <param name="Reason">稽核原因 / 稽核案號</param>
/// <param name="Status">狀態（<see cref="LabAuditStatus"/>）：Upcoming / Active / Expired / Revoked，僅依時間與撤銷狀態計算，不含暫停生效（暫停生效請見 AuditRoleMissing）</param>
/// <param name="AssignedByName">指派人員名稱</param>
/// <param name="CreatedAt">指派（建立）時間</param>
/// <param name="RevokedAt">撤銷時間；未撤銷為 null</param>
/// <param name="RevokedByName">撤銷人員名稱；未撤銷為 null</param>
/// <param name="RevokeReason">撤銷原因；未撤銷為 null</param>
/// <param name="UpdatedAt">最後修改時間；未曾修改為 null</param>
/// <param name="UpdatedByName">最後修改人員名稱；未曾修改為 null</param>
/// <param name="UpdateNote">最後一次修改的異動摘要；完整歷程請見異動歷程（GET {id}/history）</param>
/// <param name="AuditRoleMissing">稽核員目前未持有啟用中的稽核角色：指派保留但暫停生效，角色恢復後自動恢復</param>
/// <param name="EmployeeNo">稽核員員工編號；未設定為 null 或空字串</param>
/// <param name="LabCode">受稽核區域實驗室代碼；查無組織時為 null</param>
/// <param name="CategoryCode">區域實驗室所屬實驗室別（上層類別）代碼；查無時為 null</param>
/// <param name="CategoryName">區域實驗室所屬實驗室別（上層類別）名稱；查無時為 null</param>
public sealed record LabAuditAssignmentDto(
    Guid Id,
    string UserId,
    string UserName,
    string FullName,
    Guid TenantLabId,
    string LabName,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset EffectiveTo,
    string Reason,
    LabAuditStatus Status,
    string? AssignedByName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt,
    string? RevokedByName,
    string? RevokeReason,
    DateTimeOffset? UpdatedAt = null,
    string? UpdatedByName = null,
    string? UpdateNote = null,
    bool AuditRoleMissing = false,
    string? EmployeeNo = null,
    string? LabCode = null,
    string? CategoryCode = null,
    string? CategoryName = null);

/// <summary>可被指派稽核的使用者（持有啟用中的稽核角色，且使用者未刪除）</summary>
/// <param name="UserId">使用者識別鍵（GUID 字串）</param>
/// <param name="UserName">登入帳號</param>
/// <param name="FullName">姓名；可能為空</param>
/// <param name="Email">電子郵件；可能為空</param>
/// <param name="AuditRoles">使用者目前持有的稽核角色名稱（可能不只一個）</param>
public sealed record AuditorCandidateDto(string UserId, string UserName, string FullName, string? Email, IReadOnlyList<string> AuditRoles);

/// <summary>新增稽核指派（單筆；同時是批次新增的單筆明細）</summary>
/// <param name="UserId">稽核員使用者識別鍵；須持有稽核角色</param>
/// <param name="TenantLabId">受稽核的區域實驗室識別鍵；須為存在且啟用中的實驗室</param>
/// <param name="EffectiveFrom">生效起始時間（含）</param>
/// <param name="EffectiveTo">生效迄止時間（含）；須晚於起始、尚未過期，且期間不超過一年</param>
/// <param name="Reason">稽核原因 / 稽核案號；必填</param>
public sealed record CreateLabAuditRequest(Guid UserId, Guid TenantLabId, DateTimeOffset EffectiveFrom, DateTimeOffset EffectiveTo, string Reason);

/// <summary>批次新增稽核指派：每筆明細各有稽核員、實驗室、起訖期間與原因</summary>
/// <param name="Items">明細清單；至少 1 筆、最多 100 筆。同稽核員同實驗室期間重疊（含批次內互相重疊）會被擋下</param>
public sealed record BatchCreateLabAuditRequest(IReadOnlyList<CreateLabAuditRequest> Items);

/// <summary>批次明細驗證結果（Index 為 0 起算的序號）；Error 非 null 表示此筆不合格，Warnings 為不阻擋的提醒</summary>
/// <param name="Index">對應送出明細的序號（0 起算，依送出順序）</param>
/// <param name="Succeeded">此筆是否通過驗證（無錯誤）</param>
/// <param name="Error">不合格原因；通過時為 null</param>
/// <param name="Warnings">不阻擋建立的提醒，例如同一稽核員在不同實驗室同期已有指派</param>
public sealed record BatchLabAuditItemResult(int Index, bool Succeeded, string? Error, IReadOnlyList<string> Warnings);

/// <summary>批次新增結果；全有全無：任一筆不合格則整批不寫入（Created = 0）</summary>
/// <param name="Succeeded">整批是否成功：dryRun 代表全部通過；建立模式代表已全部寫入</param>
/// <param name="Message">可直接顯示的結果訊息</param>
/// <param name="Created">實際建立的筆數；dryRun 或失敗時為 0</param>
/// <param name="Items">逐筆驗證結果；整批層級錯誤（例如筆數超過上限）時為空</param>
public sealed record BatchCreateLabAuditResult(bool Succeeded, string Message, int Created, IReadOnlyList<BatchLabAuditItemResult> Items);

/// <summary>批次永久刪除已撤銷的稽核指派</summary>
/// <param name="Ids">稽核指派識別鍵清單；至少 1 筆、最多 100 筆，重複者視為一筆。每筆都必須是「已撤銷」狀態</param>
public sealed record BatchDeleteLabAuditRequest(IReadOnlyList<Guid> Ids);

/// <summary>批次刪除結果；全有全無：任一筆不符資格則整批不刪除（Deleted = 0）</summary>
/// <param name="Succeeded">整批是否已全部刪除</param>
/// <param name="Message">可直接顯示的結果訊息</param>
/// <param name="Deleted">實際刪除的筆數；失敗時為 0</param>
/// <param name="Items">逐筆結果（Index 為去除重複後、依送出順序的 0 起算序號）；整批層級錯誤時為空</param>
public sealed record BatchDeleteLabAuditResult(bool Succeeded, string Message, int Deleted, IReadOnlyList<BatchLabAuditItemResult> Items);

/// <summary>稽核指派異動歷程事件（Action：created / updated / revoked / restored）</summary>
public sealed record LabAuditHistoryDto(Guid Id, string Action, string? ActorName, DateTimeOffset OccurredAt, string Summary);

/// <summary>修改稽核指派：可調整稽核員、實驗室、期間與原因（已撤銷或已到期者不可修改）</summary>
public sealed record UpdateLabAuditRequest(Guid UserId, Guid TenantLabId, DateTimeOffset EffectiveFrom, DateTimeOffset EffectiveTo, string Reason);

/// <summary>稽核指派分頁查詢條件（POST api/v1/lab-audits/search 的 Request Body）；所有條件以 AND 組合，null / 空白＝不限</summary>
public sealed record LabAuditSearchRequest
{
    /// <summary>限定單一受稽核實驗室（實驗室管理頁籤使用）</summary>
    public Guid? TenantLabId { get; init; }

    /// <summary>限定單一稽核員</summary>
    public Guid? UserId { get; init; }

    /// <summary>限定多間受稽核實驗室（實驗室別 / 區域挑選結果）；空集合視為不限</summary>
    public IReadOnlyList<Guid>? TenantLabIds { get; init; }

    /// <summary>人員編號：模糊查詢，空白分隔多個關鍵字須全部符合</summary>
    public string? EmployeeNo { get; init; }

    /// <summary>人員姓名：模糊查詢（比對姓名與登入帳號），空白分隔多個關鍵字須全部符合</summary>
    public string? UserName { get; init; }

    /// <summary>使用者帳號：僅比對登入帳號（UserName）的模糊查詢，空白分隔多個關鍵字須全部符合</summary>
    public string? UserAccount { get; init; }

    /// <summary>關鍵字：比對稽核原因 / 案號，以及稽核員姓名、帳號、員工編號</summary>
    public string? Keyword { get; init; }

    /// <summary>
    /// 狀態（<see cref="LabAuditStatus"/>）：Active（稽核中）/ Upcoming（尚未開始）/ Suspended（暫停生效）/ Expired / Revoked；null＝全部。
    /// 其中 Active、Upcoming 不含暫停生效者。可用狀態清單見 GET api/v1/statuses/org.labAudit。
    /// </summary>
    public LabAuditStatus? Status { get; init; }

    /// <summary>true＝只列「即將到期」：稽核中（不含暫停生效）且 7 天內到期；可與 Status 並用（取交集）</summary>
    public bool ExpiringSoon { get; init; }

    /// <summary>期間條件：overlap（與區間重疊，預設）/ within（完全落在區間內）/ start（起日在區間內）</summary>
    public string? RangeMode { get; init; }

    /// <summary>期間起（含）；通常為使用者所選日期的當地 00:00</summary>
    public DateTimeOffset? RangeFrom { get; init; }

    /// <summary>期間迄（不含）；通常為使用者所選日期的隔日當地 00:00，讓所選日期整天都算在內</summary>
    public DateTimeOffset? RangeToExclusive { get; init; }

    /// <summary>排序欄位：status（預設，稽核中 / 未開始排前，再依起日新到舊）/ name / employeeNo / from</summary>
    public string? SortBy { get; init; }

    /// <summary>是否遞減；status 欄位遞減時為「已結束者排前」</summary>
    public bool Descending { get; init; }

    /// <summary>頁碼（1 起算）</summary>
    public int PageIndex { get; init; } = 1;

    /// <summary>每頁筆數（1～100，預設 10）</summary>
    public int PageSize { get; init; } = 10;
}

/// <summary>
/// 狀態統計（供前端統計晶片）：以 <see cref="LabAuditSearchRequest.TenantLabId"/> / <see cref="LabAuditSearchRequest.UserId"/> 範圍計算，
/// 不受其他搜尋條件影響，讓使用者看見全貌。
/// </summary>
/// <param name="Total">範圍內全部筆數</param>
/// <param name="Active">稽核中（不含暫停生效）</param>
/// <param name="Expiring">即將到期（稽核中且 7 天內到期）</param>
/// <param name="Upcoming">尚未開始（不含暫停生效）</param>
/// <param name="Suspended">暫停生效（稽核員無啟用中的稽核角色，且指派尚未到期、未撤銷）</param>
/// <param name="Expired">已到期（未撤銷）</param>
/// <param name="Revoked">已撤銷</param>
public sealed record LabAuditStatusCounts(int Total, int Active, int Expiring, int Upcoming, int Suspended, int Expired, int Revoked);

/// <summary>稽核指派分頁查詢結果</summary>
/// <param name="Items">本頁資料</param>
/// <param name="TotalCount">符合條件的總筆數</param>
/// <param name="PageIndex">頁碼（1 起算）</param>
/// <param name="PageSize">每頁筆數</param>
/// <param name="Counts">狀態統計（不受搜尋條件影響）</param>
public sealed record LabAuditPagedResult(IReadOnlyList<LabAuditAssignmentDto> Items, int TotalCount, int PageIndex, int PageSize, LabAuditStatusCounts Counts);

/// <summary>
/// 稽核權限 = 稽核角色（全域權限，<see cref="ApplicationRole.RequiresAuditAssignment"/>）＋ 稽核指派（實驗室 × 起訖期間）。
/// 稽核角色的權限僅於有效指派的實驗室生效；指派期間內該實驗室會加入使用者可切換的實驗室清單。
/// </summary>
public interface ILabAuditService
{
    /// <summary>伺服器端分頁查詢（條件、排序、分頁、狀態統計皆在資料庫完成）</summary>
    Task<LabAuditPagedResult> SearchAsync(LabAuditSearchRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LabAuditAssignmentDto>> ListAsync(Guid? tenantLabId, Guid? userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditorCandidateDto>> GetAuditorCandidatesAsync(CancellationToken cancellationToken = default);

    Task<(bool Succeeded, string Message, LabAuditAssignmentDto? Assignment)> CreateAsync(CreateLabAuditRequest request, CancellationToken cancellationToken = default);

    /// <summary>批次新增（全有全無）；dryRun 只驗證並回傳逐筆錯誤與警告，不寫入</summary>
    Task<BatchCreateLabAuditResult> BatchCreateAsync(BatchCreateLabAuditRequest request, bool dryRun, CancellationToken cancellationToken = default);

    Task<(bool Succeeded, string Message, LabAuditAssignmentDto? Assignment)> UpdateAsync(Guid id, UpdateLabAuditRequest request, CancellationToken cancellationToken = default);

    Task<(bool Succeeded, string Message)> RevokeAsync(Guid id, string? reason, CancellationToken cancellationToken = default);

    /// <summary>還原已撤銷的指派：僅限原期間尚未結束者；沿用原期間，並寫入「還原」歷程</summary>
    Task<(bool Succeeded, string Message, LabAuditAssignmentDto? Assignment)> RestoreAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>永久刪除已撤銷的指派（無法復原；連同其異動歷程一併刪除）</summary>
    Task<(bool Succeeded, string Message)> DeleteRevokedAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>批次永久刪除已撤銷的指派（全有全無）</summary>
    Task<BatchDeleteLabAuditResult> BatchDeleteRevokedAsync(BatchDeleteLabAuditRequest request, CancellationToken cancellationToken = default);

    /// <summary>完整異動歷程（由舊到新）；找不到指派時回傳 null</summary>
    Task<IReadOnlyList<LabAuditHistoryDto>?> GetHistoryAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>使用者目前有效的稽核指派（實驗室 → 迄日）</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetActiveLabsAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 使用者目前有效的稽核指派期間（實驗室 → 起日、迄日）。同一實驗室有多筆有效指派時，取涵蓋範圍（最早起日、最晚迄日）。
    /// 失去稽核角色而暫停生效者不會出現。
    /// </summary>
    Task<IReadOnlyDictionary<Guid, (DateTimeOffset From, DateTimeOffset To)>> GetActivePeriodsAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class LabAuditService(
    DbContext dbContext,
    UserManager<ApplicationUser> userManager,
    IOrganizationIntegrationService orgIntegrationService,
    IPermissionChangeNotifier permissionChangeNotifier,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider,
    ILogger<LabAuditService> logger) : ILabAuditService
{
    /// <summary>單次指派最長期間（避免以稽核指派取代人事歸屬）</summary>
    private static readonly TimeSpan MaxDuration = TimeSpan.FromDays(366);

    /// <summary>單次批次最多明細筆數</summary>
    private const int MaxBatchSize = 100;

    public async Task<IReadOnlyList<LabAuditAssignmentDto>> ListAsync(Guid? tenantLabId, Guid? userId, CancellationToken cancellationToken = default)
    {
        var query = dbContext.Set<LabAuditAssignment>().AsNoTracking();
        if (tenantLabId.HasValue) query = query.Where(a => a.TenantLabId == tenantLabId.Value);
        if (userId.HasValue) query = query.Where(a => a.UserId == userId.Value);

        var items = await query.OrderByDescending(a => a.EffectiveFrom).Take(500)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return await ToDtosAsync(items, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>「即將到期」門檻（天）</summary>
    private const int ExpiringDays = 7;

    public async Task<LabAuditPagedResult> SearchAsync(LabAuditSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow();
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var pageIndex = Math.Max(1, request.PageIndex);

        // 範圍（實驗室 / 稽核員）：統計以此為準
        var scope = dbContext.Set<LabAuditAssignment>().AsNoTracking().AsQueryable();
        if (request.TenantLabId.HasValue) scope = scope.Where(a => a.TenantLabId == request.TenantLabId.Value);
        if (request.UserId.HasValue) scope = scope.Where(a => a.UserId == request.UserId.Value);

        // 目前持有啟用中稽核角色的使用者（子查詢，不落地）
        var holders = from ur in dbContext.Set<IdentityUserRole<Guid>>().AsNoTracking()
                      join r in dbContext.Set<ApplicationRole>().AsNoTracking() on ur.RoleId equals r.Id
                      where r.RequiresAuditAssignment && !r.IsDeleted && r.Status != RoleStatus.Disabled
                      select ur.UserId;

        var counts = await BuildCountsAsync(scope, holders, now, cancellationToken).ConfigureAwait(false);

        // ===== 搜尋條件 =====
        var query = scope;
        if (request.TenantLabIds is { Count: > 0 } labIds)
        {
            var ids = labIds.Distinct().ToList();
            query = query.Where(a => ids.Contains(a.TenantLabId));
        }

        var users = dbContext.Set<ApplicationUser>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(request.EmployeeNo))
        {
            var matched = users;
            foreach (var token in Tokens(request.EmployeeNo))
                matched = matched.Where(u => u.EmployeeNo != null && u.EmployeeNo.Contains(token));
            var matchedIds = matched.Select(u => u.Id);
            query = query.Where(a => matchedIds.Contains(a.UserId));
        }

        if (!string.IsNullOrWhiteSpace(request.UserName))
        {
            var matched = users;
            foreach (var token in Tokens(request.UserName))
                matched = matched.Where(u => (u.FullName != null && u.FullName.Contains(token)) || (u.UserName != null && u.UserName.Contains(token)));
            var matchedIds = matched.Select(u => u.Id);
            query = query.Where(a => matchedIds.Contains(a.UserId));
        }

        if (!string.IsNullOrWhiteSpace(request.UserAccount))
        {
            var matched = users;
            foreach (var token in Tokens(request.UserAccount))
                matched = matched.Where(u => u.UserName != null && u.UserName.Contains(token));
            var matchedIds = matched.Select(u => u.Id);
            query = query.Where(a => matchedIds.Contains(a.UserId));
        }

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var q = request.Keyword.Trim();
            var keywordUsers = users
                .Where(u => (u.FullName != null && u.FullName.Contains(q)) || (u.UserName != null && u.UserName.Contains(q)) ||
                            (u.EmployeeNo != null && u.EmployeeNo.Contains(q)))
                .Select(u => u.Id);
            query = query.Where(a => a.Reason.Contains(q) || keywordUsers.Contains(a.UserId));
        }

        // 期間（RangeToExclusive 為不含的上界）：overlap 與區間重疊；within 完全落在區間內；start 起日落在區間內
        var from = request.RangeFrom;
        var to = request.RangeToExclusive;
        var mode = request.RangeMode?.Trim().ToLowerInvariant();
        if (from.HasValue)
        {
            var f = from.Value;
            query = mode is "within" or "start" ? query.Where(a => a.EffectiveFrom >= f) : query.Where(a => a.EffectiveTo >= f);
        }

        if (to.HasValue)
        {
            var t = to.Value;
            query = mode == "within" ? query.Where(a => a.EffectiveTo < t) : query.Where(a => a.EffectiveFrom < t);
        }

        query = ApplyStatus(query, holders, request.Status, request.ExpiringSoon, now);

        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);

        // ===== 排序（加 Id 作最後鍵，確保翻頁穩定）=====
        var desc = request.Descending;
        IOrderedQueryable<LabAuditAssignment> ordered = request.SortBy?.Trim().ToLowerInvariant() switch
        {
            "name" => desc
                ? query.OrderByDescending(a => users.Where(u => u.Id == a.UserId).Select(u => u.FullName).FirstOrDefault())
                : query.OrderBy(a => users.Where(u => u.Id == a.UserId).Select(u => u.FullName).FirstOrDefault()),
            "employeeno" => desc
                ? query.OrderByDescending(a => users.Where(u => u.Id == a.UserId).Select(u => u.EmployeeNo).FirstOrDefault())
                : query.OrderBy(a => users.Where(u => u.Id == a.UserId).Select(u => u.EmployeeNo).FirstOrDefault()),
            "from" => desc ? query.OrderByDescending(a => a.EffectiveFrom) : query.OrderBy(a => a.EffectiveFrom),
            _ => desc
                ? query.OrderByDescending(a => a.RevokedAt == null && a.EffectiveFrom <= now && a.EffectiveTo >= now ? 0 : a.RevokedAt == null && a.EffectiveFrom > now ? 1 : 2)
                    .ThenByDescending(a => a.EffectiveFrom)
                : query.OrderBy(a => a.RevokedAt == null && a.EffectiveFrom <= now && a.EffectiveTo >= now ? 0 : a.RevokedAt == null && a.EffectiveFrom > now ? 1 : 2)
                    .ThenByDescending(a => a.EffectiveFrom)
        };

        var page = await ordered.ThenBy(a => a.Id)
            .Skip((pageIndex - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var items = page.Count == 0 ? [] : await ToDtosAsync(page, cancellationToken).ConfigureAwait(false);
        return new LabAuditPagedResult(items, total, pageIndex, pageSize, counts);
    }

    private static IEnumerable<string> Tokens(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// 套用狀態篩選。原始狀態（時間＋撤銷）：Active / Upcoming / Expired / Revoked；
    /// 暫停生效 = 原始狀態為 Active 或 Upcoming，且稽核員已無稽核角色；Active / Upcoming 只含未暫停者。
    /// expiringSoon 另外限定「稽核中且 7 天內到期」。
    /// </summary>
    private static IQueryable<LabAuditAssignment> ApplyStatus(
        IQueryable<LabAuditAssignment> query, IQueryable<Guid> holders, LabAuditStatus? status, bool expiringSoon, DateTimeOffset now)
    {
        query = status switch
        {
            LabAuditStatus.Active => query.Where(a => a.RevokedAt == null && a.EffectiveFrom <= now && a.EffectiveTo >= now && holders.Contains(a.UserId)),
            LabAuditStatus.Upcoming => query.Where(a => a.RevokedAt == null && a.EffectiveFrom > now && holders.Contains(a.UserId)),
            LabAuditStatus.Suspended => query.Where(a => a.RevokedAt == null && a.EffectiveTo >= now && !holders.Contains(a.UserId)),
            LabAuditStatus.Expired => query.Where(a => a.RevokedAt == null && a.EffectiveTo < now),
            LabAuditStatus.Revoked => query.Where(a => a.RevokedAt != null),
            _ => query
        };

        if (!expiringSoon) return query;

        var soon = now.AddDays(ExpiringDays);
        return query.Where(a => a.RevokedAt == null && a.EffectiveFrom <= now && a.EffectiveTo >= now && a.EffectiveTo <= soon && holders.Contains(a.UserId));
    }

    private static async Task<LabAuditStatusCounts> BuildCountsAsync(
        IQueryable<LabAuditAssignment> scope, IQueryable<Guid> holders, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // DbContext 不可並行：逐一計數（皆為單純 COUNT，範圍已受索引欄位限制）
        async Task<int> CountAsync(LabAuditStatus? status, bool expiringSoon = false) =>
            await ApplyStatus(scope, holders, status, expiringSoon, now).CountAsync(cancellationToken).ConfigureAwait(false);

        return new LabAuditStatusCounts(
            await CountAsync(null).ConfigureAwait(false),
            await CountAsync(LabAuditStatus.Active).ConfigureAwait(false),
            await CountAsync(null, expiringSoon: true).ConfigureAwait(false),
            await CountAsync(LabAuditStatus.Upcoming).ConfigureAwait(false),
            await CountAsync(LabAuditStatus.Suspended).ConfigureAwait(false),
            await CountAsync(LabAuditStatus.Expired).ConfigureAwait(false),
            await CountAsync(LabAuditStatus.Revoked).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<AuditorCandidateDto>> GetAuditorCandidatesAsync(CancellationToken cancellationToken = default)
    {
        var auditRoles = await dbContext.Set<ApplicationRole>().AsNoTracking()
            .Where(r => r.RequiresAuditAssignment && !r.IsDeleted && r.Status != RoleStatus.Disabled && r.Name != null)
            .Select(r => r.Name!)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var candidates = new Dictionary<Guid, (ApplicationUser User, List<string> Roles)>();
        foreach (var roleName in auditRoles)
        {
            foreach (var user in await userManager.GetUsersInRoleAsync(roleName).ConfigureAwait(false))
            {
                if (user.IsDeleted) continue;
                if (!candidates.TryGetValue(user.Id, out var entry)) candidates[user.Id] = entry = (user, []);
                entry.Roles.Add(roleName);
            }
        }

        return candidates.Values
            .OrderBy(c => c.User.FullName, StringComparer.CurrentCulture)
            .Select(c => new AuditorCandidateDto(c.User.Id.ToString(), c.User.UserName ?? string.Empty, c.User.FullName, c.User.Email, c.Roles))
            .ToList();
    }

    /// <summary>
    /// 稽核員於目標實驗室所屬「實驗室別」（上層組織）下若有歸屬，但歸屬已全部停用／失效，則不得指派稽核；
    /// 於該實驗室別完全沒有歸屬者不受限（稽核員本來就可跨實驗室別）。
    /// 僅計入主要／兼任歸屬，支援（Support）歸屬不視為歸屬於該實驗室別。
    /// </summary>
    /// <returns>錯誤訊息；通過檢查為 null</returns>
    private async Task<string?> CheckLabCategoryMembershipAsync(
        Guid userId, string userDisplay, OrganizationInfoContract lab, CancellationToken cancellationToken)
    {
        if (lab.ParentTenantLabId is not { } categoryId) return null;

        var mappings = await dbContext.Set<UserLabMapping>().AsNoTracking()
            .Where(m => m.UserId == userId && m.AssignmentType != LabAssignmentType.Support)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (mappings.Count == 0) return null;

        var now = timeProvider.GetUtcNow();
        bool hasMembership = false;
        foreach (var mapping in mappings)
        {
            var org = mapping.TenantLabId == lab.TenantLabId
                ? lab
                : await orgIntegrationService.GetOrganizationByIdAsync(mapping.TenantLabId, cancellationToken).ConfigureAwait(false);
            if (org?.ParentTenantLabId != categoryId) continue;

            hasMembership = true;
            if (mapping.IsValidAt(now)) return null;
        }

        if (!hasMembership) return null;
        var category = string.IsNullOrWhiteSpace(lab.ParentLabCode) ? lab.ParentLabName : lab.ParentLabCode;
        return $"使用者「{userDisplay}」於實驗室別「{category}」的歸屬已全部停用，無法指派稽核該實驗室別。";
    }

    public async Task<(bool Succeeded, string Message, LabAuditAssignmentDto? Assignment)> CreateAsync(
        CreateLabAuditRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = timeProvider.GetUtcNow();
        if (ValidateCreateFields(request, now) is { } fieldError) return (false, fieldError, null);

        var user = await userManager.FindByIdAsync(request.UserId.ToString()).ConfigureAwait(false);
        if (user is null || user.IsDeleted) return (false, "找不到指定的使用者。", null);

        // 須持有稽核角色：指派本身不授予權限，權限來自稽核角色
        var candidates = await GetAuditorCandidatesAsync(cancellationToken).ConfigureAwait(false);
        if (candidates.All(c => c.UserId != user.Id.ToString()))
        {
            return (false, $"使用者「{Display(user)}」未持有稽核角色（例：各區實驗室稽核員），請先於角色管理指派。", null);
        }

        var lab = await orgIntegrationService.GetOrganizationByIdAsync(request.TenantLabId, cancellationToken).ConfigureAwait(false);
        if (lab is null) return (false, "找不到指定的區域實驗室。", null);
        if (!lab.IsActive) return (false, $"實驗室「{lab.Name}」已停用，無法指派稽核。", null);
        if (await CheckLabCategoryMembershipAsync(user.Id, Display(user), lab, cancellationToken).ConfigureAwait(false) is { } membershipError)
        {
            return (false, membershipError, null);
        }

        bool overlaps = await dbContext.Set<LabAuditAssignment>().AsNoTracking()
            .AnyAsync(a => a.UserId == user.Id && a.TenantLabId == request.TenantLabId && a.RevokedAt == null &&
                           a.EffectiveFrom <= request.EffectiveTo && a.EffectiveTo >= request.EffectiveFrom, cancellationToken)
            .ConfigureAwait(false);
        if (overlaps) return (false, "此使用者於該實驗室已有期間重疊的稽核指派，請調整期間或先撤銷既有指派。", null);

        var (actorId, actorName) = CurrentActor();
        var entity = new LabAuditAssignment
        {
            UserId = user.Id,
            TenantLabId = request.TenantLabId,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            Reason = request.Reason.Trim(),
            AssignedBy = actorId,
            AssignedByName = actorName,
            CreatedAt = now
        };
        dbContext.Set<LabAuditAssignment>().Add(entity);
        AddHistory(entity.Id, "created", actorId, actorName, now,
            $"指派「{Display(user)}」稽核「{lab.Name}」：{entity.EffectiveFrom.ToLocalTime():yyyy-MM-dd}～{entity.EffectiveTo.ToLocalTime():yyyy-MM-dd}；原因：{entity.Reason}");
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await permissionChangeNotifier.NotifyUsersAsync([user.Id.ToString()], "lab-audit-assigned", cancellationToken).ConfigureAwait(false);
        logger.LogInformation("[LabAudit] {Actor} 指派 {User} 稽核實驗室 {Lab}：{From:yyyy-MM-dd} ～ {To:yyyy-MM-dd}（{Reason}）",
            actorName, user.UserName, lab.Name, entity.EffectiveFrom, entity.EffectiveTo, entity.Reason);

        var dto = (await ToDtosAsync([entity], cancellationToken).ConfigureAwait(false))[0];
        return (true, $"已指派「{Display(user)}」稽核「{lab.Name}」。", dto);
    }

    /// <summary>新增 / 批次新增共用的欄位驗證（不含資料庫查詢）；通過回傳 null</summary>
    private static string? ValidateCreateFields(CreateLabAuditRequest request, DateTimeOffset now)
    {
        if (request.TenantLabId == Guid.Empty) return "實驗室識別碼無效。";
        if (string.IsNullOrWhiteSpace(request.Reason)) return "請填寫稽核原因或稽核案號。";
        if (request.EffectiveTo <= request.EffectiveFrom) return "迄日必須晚於起日。";
        if (request.EffectiveTo - request.EffectiveFrom > MaxDuration) return "單次稽核指派期間不可超過一年。";
        if (request.EffectiveTo < now) return "迄日已過，無法建立已失效的指派。";
        return null;
    }

    private static bool PeriodsOverlap(DateTimeOffset aFrom, DateTimeOffset aTo, DateTimeOffset bFrom, DateTimeOffset bTo) =>
        aFrom <= bTo && aTo >= bFrom;

    private static string PeriodText(DateTimeOffset from, DateTimeOffset to) =>
        $"{from.ToLocalTime():yyyy-MM-dd}～{to.ToLocalTime():yyyy-MM-dd}";

    public async Task<BatchCreateLabAuditResult> BatchCreateAsync(BatchCreateLabAuditRequest request, bool dryRun, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var items = request.Items ?? [];
        if (items.Count == 0) return new BatchCreateLabAuditResult(false, "請至少提供一筆指派明細。", 0, []);
        if (items.Count > MaxBatchSize) return new BatchCreateLabAuditResult(false, $"單次批次最多 {MaxBatchSize} 筆，請分批建立。", 0, []);

        var now = timeProvider.GetUtcNow();
        var errors = new string?[items.Count];
        var warnings = Enumerable.Range(0, items.Count).Select(_ => new List<string>()).ToArray();

        // 快取：批次內重複出現的稽核員 / 實驗室只查詢一次
        var auditorIds = (await GetAuditorCandidatesAsync(cancellationToken).ConfigureAwait(false)).Select(c => c.UserId).ToHashSet();
        var users = new Dictionary<Guid, ApplicationUser?>();
        var labs = new Dictionary<Guid, (string Name, bool IsActive)?>();

        async Task<ApplicationUser?> GetUserAsync(Guid id)
        {
            if (users.TryGetValue(id, out var cached)) return cached;
            var found = await userManager.FindByIdAsync(id.ToString()).ConfigureAwait(false);
            return users[id] = found is { IsDeleted: false } ? found : null;
        }

        async Task<(string Name, bool IsActive)?> GetLabAsync(Guid id)
        {
            if (labs.TryGetValue(id, out var cached)) return cached;
            var org = await orgIntegrationService.GetOrganizationByIdAsync(id, cancellationToken).ConfigureAwait(false);
            return labs[id] = org is null ? null : (org.Name, org.IsActive);
        }

        async Task<string> LabNameAsync(Guid id) => (await GetLabAsync(id))?.Name ?? id.ToString()[..8];

        // 1) 逐筆驗證（欄位、稽核員、稽核角色、實驗室）
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (ValidateCreateFields(item, now) is { } fieldError)
            {
                errors[i] = fieldError;
                continue;
            }

            var user = await GetUserAsync(item.UserId).ConfigureAwait(false);
            if (user is null)
            {
                errors[i] = "找不到指定的使用者。";
                continue;
            }

            if (!auditorIds.Contains(user.Id.ToString()))
            {
                errors[i] = $"使用者「{Display(user)}」未持有稽核角色（例：各區實驗室稽核員），請先於角色管理指派。";
                continue;
            }

            var lab = await GetLabAsync(item.TenantLabId).ConfigureAwait(false);
            if (lab is null) errors[i] = "找不到指定的區域實驗室。";
            else if (!lab.Value.IsActive) errors[i] = $"實驗室「{lab.Value.Name}」已停用，無法指派稽核。";
            else
            {
                var org = await orgIntegrationService.GetOrganizationByIdAsync(item.TenantLabId, cancellationToken).ConfigureAwait(false);
                if (org is not null)
                {
                    errors[i] = await CheckLabCategoryMembershipAsync(user.Id, Display(user), org, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // 2) 與資料庫既有（未撤銷）指派比對：單次查詢涵蓋批次內所有稽核員
        var validIdx = Enumerable.Range(0, items.Count).Where(i => errors[i] is null).ToList();
        if (validIdx.Count > 0)
        {
            var userIds = validIdx.Select(i => items[i].UserId).Distinct().ToList();
            var minFrom = validIdx.Min(i => items[i].EffectiveFrom);
            var maxTo = validIdx.Max(i => items[i].EffectiveTo);
            var existing = await dbContext.Set<LabAuditAssignment>().AsNoTracking()
                .Where(a => userIds.Contains(a.UserId) && a.RevokedAt == null && a.EffectiveFrom <= maxTo && a.EffectiveTo >= minFrom)
                .Select(a => new { a.UserId, a.TenantLabId, a.EffectiveFrom, a.EffectiveTo })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            foreach (var i in validIdx)
            {
                var item = items[i];
                foreach (var e in existing.Where(e => e.UserId == item.UserId && PeriodsOverlap(e.EffectiveFrom, e.EffectiveTo, item.EffectiveFrom, item.EffectiveTo)))
                {
                    if (e.TenantLabId == item.TenantLabId)
                    {
                        errors[i] ??= "此使用者於該實驗室已有期間重疊的稽核指派，請調整期間或先撤銷既有指派。";
                    }
                    else
                    {
                        // 不同實驗室同期：權限以實驗室為單位生效，技術上不衝突，僅提醒排程
                        warnings[i].Add($"此稽核員同期另在「{await LabNameAsync(e.TenantLabId).ConfigureAwait(false)}」已有稽核指派（{PeriodText(e.EffectiveFrom, e.EffectiveTo)}）。");
                    }
                }
            }

            // 3) 批次內互相比對（資料庫檢查看不到尚未寫入的明細）
            for (int a = 0; a < validIdx.Count; a++)
            {
                for (int b = a + 1; b < validIdx.Count; b++)
                {
                    int i = validIdx[a], j = validIdx[b];
                    var x = items[i];
                    var y = items[j];
                    if (x.UserId != y.UserId || !PeriodsOverlap(x.EffectiveFrom, x.EffectiveTo, y.EffectiveFrom, y.EffectiveTo)) continue;

                    if (x.TenantLabId == y.TenantLabId)
                    {
                        errors[j] ??= $"與本批次第 {i + 1} 筆（同稽核員、同實驗室）期間重疊。";
                    }
                    else
                    {
                        warnings[j].Add($"與本批次第 {i + 1} 筆同期（稽核員同時稽核「{await LabNameAsync(x.TenantLabId).ConfigureAwait(false)}」）。");
                    }
                }
            }
        }

        var results = Enumerable.Range(0, items.Count)
            .Select(i => new BatchLabAuditItemResult(i, errors[i] is null, errors[i], warnings[i]))
            .ToList();

        int errorCount = errors.Count(e => e is not null);
        if (errorCount > 0)
        {
            return new BatchCreateLabAuditResult(false, $"有 {errorCount} 筆明細不合格，整批未建立；請修正後重試。", 0, results);
        }

        if (dryRun) return new BatchCreateLabAuditResult(true, $"驗證通過，共 {items.Count} 筆可建立。", 0, results);

        // 4) 全有全無：所有指派與歷程事件於同一次儲存寫入
        var (actorId, actorName) = CurrentActor();
        foreach (var item in items)
        {
            var user = users[item.UserId]!;
            var labName = (await GetLabAsync(item.TenantLabId).ConfigureAwait(false))!.Value.Name;
            var entity = new LabAuditAssignment
            {
                UserId = user.Id,
                TenantLabId = item.TenantLabId,
                EffectiveFrom = item.EffectiveFrom,
                EffectiveTo = item.EffectiveTo,
                Reason = item.Reason.Trim(),
                AssignedBy = actorId,
                AssignedByName = actorName,
                CreatedAt = now
            };
            dbContext.Set<LabAuditAssignment>().Add(entity);
            AddHistory(entity.Id, "created", actorId, actorName, now,
                $"（批次）指派「{Display(user)}」稽核「{labName}」：{PeriodText(entity.EffectiveFrom, entity.EffectiveTo)}；原因：{entity.Reason}");
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var affected = items.Select(i => i.UserId.ToString()).Distinct().ToList();
        await permissionChangeNotifier.NotifyUsersAsync(affected, "lab-audit-assigned", cancellationToken).ConfigureAwait(false);
        logger.LogInformation("[LabAudit] {Actor} 批次指派稽核 {Count} 筆（稽核員 {Users} 位）", actorName, items.Count, affected.Count);

        return new BatchCreateLabAuditResult(true, $"已建立 {items.Count} 筆稽核指派。", items.Count, results);
    }

    public async Task<(bool Succeeded, string Message, LabAuditAssignmentDto? Assignment)> UpdateAsync(
        Guid id, UpdateLabAuditRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var entity = await dbContext.Set<LabAuditAssignment>().FirstOrDefaultAsync(a => a.Id == id, cancellationToken).ConfigureAwait(false);
        if (entity is null) return (false, "找不到指定的稽核指派。", null);
        if (entity.RevokedAt is not null) return (false, "此稽核指派已撤銷，不可修改。", null);

        var now = timeProvider.GetUtcNow();
        if (entity.EffectiveTo < now) return (false, "此稽核指派已到期，不可修改（請另行新增）。", null);

        if (request.TenantLabId == Guid.Empty) return (false, "實驗室識別碼無效。", null);
        if (string.IsNullOrWhiteSpace(request.Reason)) return (false, "請填寫稽核原因或稽核案號。", null);
        if (request.EffectiveTo <= request.EffectiveFrom) return (false, "迄日必須晚於起日。", null);
        if (request.EffectiveTo - request.EffectiveFrom > MaxDuration) return (false, "單次稽核指派期間不可超過一年。", null);
        if (request.EffectiveTo < now) return (false, "迄日已過，無法改成已失效的期間；如需終止請使用撤銷。", null);

        var user = await userManager.FindByIdAsync(request.UserId.ToString()).ConfigureAwait(false);
        if (user is null || user.IsDeleted) return (false, "找不到指定的使用者。", null);

        var candidates = await GetAuditorCandidatesAsync(cancellationToken).ConfigureAwait(false);
        if (candidates.All(c => c.UserId != user.Id.ToString()))
        {
            return (false, $"使用者「{Display(user)}」未持有稽核角色（例：各區實驗室稽核員），請先於角色管理指派。", null);
        }

        var lab = await orgIntegrationService.GetOrganizationByIdAsync(request.TenantLabId, cancellationToken).ConfigureAwait(false);
        if (lab is null) return (false, "找不到指定的區域實驗室。", null);
        if (!lab.IsActive) return (false, $"實驗室「{lab.Name}」已停用，無法指派稽核。", null);
        if (await CheckLabCategoryMembershipAsync(user.Id, Display(user), lab, cancellationToken).ConfigureAwait(false) is { } membershipError)
        {
            return (false, membershipError, null);
        }

        bool overlaps = await dbContext.Set<LabAuditAssignment>().AsNoTracking()
            .AnyAsync(a => a.Id != id && a.UserId == user.Id && a.TenantLabId == request.TenantLabId && a.RevokedAt == null &&
                           a.EffectiveFrom <= request.EffectiveTo && a.EffectiveTo >= request.EffectiveFrom, cancellationToken)
            .ConfigureAwait(false);
        if (overlaps) return (false, "此使用者於該實驗室已有期間重疊的稽核指派，請調整期間或先撤銷既有指派。", null);

        // 異動摘要：只記錄實際有變更的欄位，保留修改前後的值以供追溯（紀錄本身不刪除）
        var oldUserId = entity.UserId;
        var oldLabId = entity.TenantLabId;
        var changes = new List<string>();
        if (oldUserId != user.Id)
        {
            var oldUser = await userManager.FindByIdAsync(oldUserId.ToString()).ConfigureAwait(false);
            changes.Add($"稽核員：{(oldUser is null ? oldUserId.ToString()[..8] : Display(oldUser))} → {Display(user)}");
        }

        if (oldLabId != request.TenantLabId)
        {
            var oldLab = await orgIntegrationService.GetOrganizationByIdAsync(oldLabId, cancellationToken).ConfigureAwait(false);
            changes.Add($"實驗室：{oldLab?.Name ?? oldLabId.ToString()[..8]} → {lab.Name}");
        }

        if (entity.EffectiveFrom != request.EffectiveFrom || entity.EffectiveTo != request.EffectiveTo)
        {
            changes.Add($"期間：{entity.EffectiveFrom.ToLocalTime():yyyy-MM-dd}～{entity.EffectiveTo.ToLocalTime():yyyy-MM-dd} → " +
                        $"{request.EffectiveFrom.ToLocalTime():yyyy-MM-dd}～{request.EffectiveTo.ToLocalTime():yyyy-MM-dd}");
        }

        var newReason = request.Reason.Trim();
        if (!string.Equals(entity.Reason, newReason, StringComparison.Ordinal))
        {
            changes.Add($"原因：{entity.Reason} → {newReason}");
        }

        if (changes.Count == 0) return (false, "內容沒有任何變更。", null);

        var (updateActorId, actorName) = CurrentActor();
        entity.UserId = user.Id;
        entity.TenantLabId = request.TenantLabId;
        entity.EffectiveFrom = request.EffectiveFrom;
        entity.EffectiveTo = request.EffectiveTo;
        entity.Reason = newReason;
        entity.UpdatedAt = now;
        entity.UpdatedByName = actorName;
        var note = string.Join("；", changes);
        entity.UpdateNote = note.Length > 1000 ? note[..1000] : note;
        AddHistory(entity.Id, "updated", updateActorId, actorName, now, note);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 稽核員變更時，原稽核員的權限須立即失效，新稽核員立即生效
        var affectedUsers = new HashSet<string> { user.Id.ToString(), oldUserId.ToString() };
        await permissionChangeNotifier.NotifyUsersAsync(affectedUsers.ToList(), "lab-audit-updated", cancellationToken).ConfigureAwait(false);
        logger.LogInformation("[LabAudit] {Actor} 修改稽核指派 {Id}：{Note}", actorName, id, entity.UpdateNote);

        var dto = (await ToDtosAsync([entity], cancellationToken).ConfigureAwait(false))[0];
        return (true, "已更新稽核指派。", dto);
    }

    public async Task<(bool Succeeded, string Message)> RevokeAsync(Guid id, string? reason, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) return (false, "請填寫撤銷原因。");

        var entity = await dbContext.Set<LabAuditAssignment>().FirstOrDefaultAsync(a => a.Id == id, cancellationToken).ConfigureAwait(false);
        if (entity is null) return (false, "找不到指定的稽核指派。");
        if (entity.RevokedAt is not null) return (false, "此稽核指派已撤銷。");

        var now = timeProvider.GetUtcNow();
        if (entity.EffectiveTo < now) return (false, "此稽核指派已到期，無須撤銷。");

        var (revokeActorId, actorName) = CurrentActor();
        entity.RevokedAt = now;
        entity.RevokedByName = actorName;
        entity.RevokeReason = reason.Trim();
        AddHistory(entity.Id, "revoked", revokeActorId, actorName, now, $"撤銷原因：{entity.RevokeReason}");
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await permissionChangeNotifier.NotifyUsersAsync([entity.UserId.ToString()], "lab-audit-revoked", cancellationToken).ConfigureAwait(false);
        logger.LogInformation("[LabAudit] {Actor} 撤銷稽核指派 {Id}（{Reason}）", actorName, id, entity.RevokeReason);
        return (true, "已撤銷稽核指派，該使用者於此實驗室的稽核權限立即失效。");
    }

    public async Task<(bool Succeeded, string Message, LabAuditAssignmentDto? Assignment)> RestoreAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await dbContext.Set<LabAuditAssignment>().FirstOrDefaultAsync(a => a.Id == id, cancellationToken).ConfigureAwait(false);
        if (entity is null) return (false, "找不到指定的稽核指派。", null);
        if (entity.RevokedAt is null) return (false, "此稽核指派未被撤銷，無須還原。", null);

        var now = timeProvider.GetUtcNow();
        if (entity.EffectiveTo < now) return (false, "原稽核期間已結束，無法還原；請重新新增稽核指派。", null);

        var user = await userManager.FindByIdAsync(entity.UserId.ToString()).ConfigureAwait(false);
        if (user is null || user.IsDeleted) return (false, "原稽核員已不存在或已刪除，無法還原。", null);

        var lab = await orgIntegrationService.GetOrganizationByIdAsync(entity.TenantLabId, cancellationToken).ConfigureAwait(false);
        if (lab is null) return (false, "找不到原受稽核的區域實驗室，無法還原。", null);
        if (!lab.IsActive) return (false, $"實驗室「{lab.Name}」已停用，無法還原稽核指派。", null);
        if (await CheckLabCategoryMembershipAsync(user.Id, Display(user), lab, cancellationToken).ConfigureAwait(false) is { } membershipError)
        {
            return (false, membershipError, null);
        }

        // 還原後會再度有效：不可與同稽核員、同實驗室的其他有效指派期間重疊
        bool overlaps = await dbContext.Set<LabAuditAssignment>().AsNoTracking()
            .AnyAsync(a => a.Id != id && a.UserId == entity.UserId && a.TenantLabId == entity.TenantLabId && a.RevokedAt == null &&
                           a.EffectiveFrom <= entity.EffectiveTo && a.EffectiveTo >= entity.EffectiveFrom, cancellationToken)
            .ConfigureAwait(false);
        if (overlaps) return (false, "此稽核員於該實驗室已有期間重疊的有效稽核指派，無法還原。", null);

        var (actorId, actorName) = CurrentActor();

        // 歷史資料（歷程功能上線前撤銷者）沒有「撤銷」事件：還原清除撤銷欄位前先補上，避免軌跡遺失
        bool hasRevokedEvent = await dbContext.Set<LabAuditAssignmentHistory>().AsNoTracking()
            .AnyAsync(h => h.AssignmentId == id && h.Action == "revoked", cancellationToken).ConfigureAwait(false);
        if (!hasRevokedEvent)
        {
            AddHistory(id, "revoked", null, entity.RevokedByName ?? "未知使用者", entity.RevokedAt!.Value, $"撤銷原因：{entity.RevokeReason}");
        }

        var previousReason = entity.RevokeReason;
        entity.RevokedAt = null;
        entity.RevokedByName = null;
        entity.RevokeReason = null;
        AddHistory(id, "restored", actorId, actorName, now,
            $"還原稽核指派，沿用原期間 {entity.EffectiveFrom.ToLocalTime():yyyy-MM-dd}～{entity.EffectiveTo.ToLocalTime():yyyy-MM-dd}（原撤銷原因：{previousReason}）");
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await permissionChangeNotifier.NotifyUsersAsync([entity.UserId.ToString()], "lab-audit-restored", cancellationToken).ConfigureAwait(false);
        logger.LogInformation("[LabAudit] {Actor} 還原稽核指派 {Id}（{User} / {Lab}）", actorName, id, user.UserName, lab.Name);

        var dto = (await ToDtosAsync([entity], cancellationToken).ConfigureAwait(false))[0];
        return (true, $"已還原「{Display(user)}」對「{lab.Name}」的稽核指派。", dto);
    }

    public async Task<(bool Succeeded, string Message)> DeleteRevokedAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await BatchDeleteRevokedAsync(new BatchDeleteLabAuditRequest([id]), cancellationToken).ConfigureAwait(false);
        // 單筆：把逐筆錯誤直接當成訊息，避免只看到「整批未刪除」
        var error = result.Items.FirstOrDefault(i => !i.Succeeded)?.Error;
        return (result.Succeeded, result.Succeeded ? "已永久刪除稽核指派。" : error ?? result.Message);
    }

    public async Task<BatchDeleteLabAuditResult> BatchDeleteRevokedAsync(BatchDeleteLabAuditRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var ids = (request.Ids ?? []).Distinct().ToList();
        if (ids.Count == 0) return new BatchDeleteLabAuditResult(false, "請至少選擇一筆要刪除的稽核指派。", 0, []);
        if (ids.Count > MaxBatchSize) return new BatchDeleteLabAuditResult(false, $"單次最多刪除 {MaxBatchSize} 筆，目前 {ids.Count} 筆。", 0, []);

        var entities = await dbContext.Set<LabAuditAssignment>().Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, cancellationToken).ConfigureAwait(false);

        // 逐筆檢查：只有「已撤銷」者可永久刪除（進行中須先撤銷，已到期者保留為稽核軌跡）
        var results = new List<BatchLabAuditItemResult>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            string? error = !entities.TryGetValue(ids[i], out var e) ? "找不到指定的稽核指派（可能已被刪除）。"
                : e.RevokedAt is null ? "僅可永久刪除「已撤銷」的稽核指派；進行中請先撤銷，已到期者請保留作為稽核軌跡。"
                : null;
            results.Add(new BatchLabAuditItemResult(i, error is null, error, []));
        }

        var failed = results.Count(r => !r.Succeeded);
        if (failed > 0) return new BatchDeleteLabAuditResult(false, $"有 {failed} 筆不符合刪除條件，整批未刪除。", 0, results);

        var histories = await dbContext.Set<LabAuditAssignmentHistory>().Where(h => ids.Contains(h.AssignmentId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        dbContext.Set<LabAuditAssignmentHistory>().RemoveRange(histories);
        dbContext.Set<LabAuditAssignment>().RemoveRange(entities.Values);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var (_, actorName) = CurrentActor();
        foreach (var e in entities.Values)
        {
            logger.LogWarning("[LabAudit] {Actor} 永久刪除已撤銷的稽核指派 {Id}（稽核員 {UserId}、實驗室 {LabId}、期間 {From:yyyy-MM-dd}～{To:yyyy-MM-dd}、原因 {Reason}、撤銷原因 {RevokeReason}）",
                actorName, e.Id, e.UserId, e.TenantLabId, e.EffectiveFrom, e.EffectiveTo, e.Reason, e.RevokeReason);
        }

        return new BatchDeleteLabAuditResult(true, $"已永久刪除 {entities.Count} 筆已撤銷的稽核指派。", entities.Count, results);
    }

    public async Task<IReadOnlyList<LabAuditHistoryDto>?> GetHistoryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await dbContext.Set<LabAuditAssignment>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken).ConfigureAwait(false);
        if (entity is null) return null;

        var stored = await dbContext.Set<LabAuditAssignmentHistory>().AsNoTracking()
            .Where(h => h.AssignmentId == id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var events = stored
            .Select(h => new LabAuditHistoryDto(h.Id, h.Action, h.ActorName, h.OccurredAt, h.Summary))
            .ToList();

        // 歷程功能上線前建立的舊資料：由指派本身的欄位補出缺少的事件，讓時間軸完整
        if (stored.All(h => h.Action != "created"))
        {
            events.Add(new LabAuditHistoryDto(Guid.Empty, "created", entity.AssignedByName, entity.CreatedAt, "建立稽核指派（歷程功能上線前的紀錄，原始內容請見明細）"));
        }

        if (entity.UpdatedAt.HasValue && stored.All(h => h.Action != "updated"))
        {
            events.Add(new LabAuditHistoryDto(Guid.Empty, "updated", entity.UpdatedByName, entity.UpdatedAt.Value, entity.UpdateNote ?? "修改稽核指派"));
        }

        if (entity.RevokedAt.HasValue && stored.All(h => h.Action != "revoked"))
        {
            events.Add(new LabAuditHistoryDto(Guid.Empty, "revoked", entity.RevokedByName, entity.RevokedAt.Value, $"撤銷原因：{entity.RevokeReason}"));
        }

        return events.OrderBy(e => e.OccurredAt).ToList();
    }

    private void AddHistory(Guid assignmentId, string action, Guid? actorId, string actorName, DateTimeOffset at, string summary) =>
        dbContext.Set<LabAuditAssignmentHistory>().Add(new LabAuditAssignmentHistory
        {
            AssignmentId = assignmentId,
            Action = action,
            ActorId = actorId,
            ActorName = actorName,
            OccurredAt = at,
            Summary = summary.Length > 1500 ? summary[..1500] : summary
        });

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetActiveLabsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var periods = await GetActivePeriodsAsync(userId, cancellationToken).ConfigureAwait(false);
        return periods.ToDictionary(p => p.Key, p => p.Value.To);
    }

    public async Task<IReadOnlyDictionary<Guid, (DateTimeOffset From, DateTimeOffset To)>> GetActivePeriodsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var active = await dbContext.Set<LabAuditAssignment>().AsNoTracking()
            .Where(a => a.UserId == userId && a.RevokedAt == null && a.EffectiveFrom <= now && a.EffectiveTo >= now)
            .Select(a => new { a.TenantLabId, a.EffectiveFrom, a.EffectiveTo })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        if (active.Count == 0) return new Dictionary<Guid, (DateTimeOffset From, DateTimeOffset To)>();

        // 稽核權限 = 稽核角色 ＋ 稽核指派：失去稽核角色時指派暫停生效（不得憑指派進入實驗室），
        // 角色重新授予後自動恢復，不需重建指派
        if (!(await GetAuditRoleHolderIdsAsync([userId], cancellationToken).ConfigureAwait(false)).Contains(userId))
        {
            return new Dictionary<Guid, (DateTimeOffset From, DateTimeOffset To)>();
        }

        return active.GroupBy(a => a.TenantLabId)
            .ToDictionary(g => g.Key, g => (From: g.Min(a => a.EffectiveFrom), To: g.Max(a => a.EffectiveTo)));
    }

    /// <summary>目前持有啟用中稽核角色（RequiresAuditAssignment、未刪除、未停用）的使用者；與稽核員候選清單採相同角色條件</summary>
    private async Task<HashSet<Guid>> GetAuditRoleHolderIdsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        if (userIds.Count == 0) return [];

        var holders = await (
                from ur in dbContext.Set<IdentityUserRole<Guid>>().AsNoTracking()
                join r in dbContext.Set<ApplicationRole>().AsNoTracking() on ur.RoleId equals r.Id
                where userIds.Contains(ur.UserId) && r.RequiresAuditAssignment && !r.IsDeleted && r.Status != RoleStatus.Disabled
                select ur.UserId)
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return holders.ToHashSet();
    }

    private async Task<List<LabAuditAssignmentDto>> ToDtosAsync(IReadOnlyCollection<LabAuditAssignment> items, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var userIds = items.Select(i => i.UserId).Distinct().ToList();
        var users = await dbContext.Set<ApplicationUser>().AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.UserName, u.FullName, u.EmployeeNo })
            .ToDictionaryAsync(u => u.Id, cancellationToken).ConfigureAwait(false);

        // 稽核員目前是否仍持有稽核角色：失去角色的指派「暫停生效」（保留紀錄，角色恢復後自動恢復）
        var roleHolders = await GetAuditRoleHolderIdsAsync(userIds, cancellationToken).ConfigureAwait(false);

        // 實驗室名稱 / 代碼 / 所屬實驗室別（上層類別）：供清單顯示與篩選
        var labs = new Dictionary<Guid, (string Name, string? Code, string? CategoryCode, string? CategoryName)>();
        foreach (var labId in items.Select(i => i.TenantLabId).Distinct())
        {
            var org = await orgIntegrationService.GetOrganizationByIdAsync(labId, cancellationToken).ConfigureAwait(false);
            labs[labId] = (org?.Name ?? labId.ToString()[..8], org?.Code, org?.ParentLabCode, org?.ParentLabName);
        }

        return items.Select(a =>
        {
            users.TryGetValue(a.UserId, out var u);
            var status = a.RevokedAt is not null ? LabAuditStatus.Revoked
                : a.EffectiveTo < now ? LabAuditStatus.Expired
                : a.EffectiveFrom > now ? LabAuditStatus.Upcoming
                : LabAuditStatus.Active;
            var lab = labs[a.TenantLabId];
            return new LabAuditAssignmentDto(
                a.Id, a.UserId.ToString(), u?.UserName ?? string.Empty, u?.FullName ?? string.Empty,
                a.TenantLabId, lab.Name, a.EffectiveFrom, a.EffectiveTo, a.Reason, status,
                a.AssignedByName, a.CreatedAt, a.RevokedAt, a.RevokedByName, a.RevokeReason,
                a.UpdatedAt, a.UpdatedByName, a.UpdateNote, !roleHolders.Contains(a.UserId),
                u?.EmployeeNo, lab.Code, lab.CategoryCode, lab.CategoryName);
        }).ToList();
    }

    private static string Display(ApplicationUser user) => string.IsNullOrWhiteSpace(user.FullName) ? user.UserName ?? string.Empty : user.FullName;

    private (Guid? Id, string Name) CurrentActor()
    {
        var principal = httpContextAccessor.HttpContext?.User;
        var raw = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? principal?.FindFirst("sub")?.Value;
        return (Guid.TryParse(raw, out var id) ? id : null,
                principal?.Identity?.Name ?? principal?.FindFirst(ClaimTypes.Name)?.Value ?? "未知使用者");
    }
}
