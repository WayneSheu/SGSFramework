using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGS.Modules.WFL.Application.Rules;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Identities;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>申請人主管鏈（Depth 由近到遠）與沿途組織代碼</summary>
public sealed record ManagerChain(IReadOnlyList<ManagerChainEntry> Entries, IReadOnlyList<int> OrganizationIdsNearestFirst)
{
    public static readonly ManagerChain Empty = new([], []);
}

/// <summary>組織階層讀取：以申請人主要實驗室為起點，沿 org.Organization 父節點上溯並帶出 wf.DeptManagers 主管與職級</summary>
public interface IOrgHierarchyReader
{
    Task<ManagerChain> GetManagerChainAsync(string userId, CancellationToken ct = default);

    Task<string?> GetDeptManagerAsync(int organizationId, CancellationToken ct = default);
}

/// <summary>人員目錄：角色成員、顯示名稱、系統管理員（找不到簽核人時的退回對象）</summary>
public interface IUserDirectory
{
    Task<IReadOnlyList<string>> GetUsersInRoleAsync(string roleName, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(IEnumerable<string> userIds, CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetSystemAdminsAsync(CancellationToken ct = default);

    Task<bool> IsActiveUserAsync(string userId, CancellationToken ct = default);
}

/// <summary>
/// SQL Server 實作：遞迴 CTE 上溯組織樹（MAXRECURSION 32 + VisitedPath 防環），全程參數化。
/// 非關聯式提供者（單元測試 InMemory）時回傳空主管鏈。
/// </summary>
public sealed class SqlOrgHierarchyReader(
    WFLDbContext db,
    IServiceProvider services,
    ILogger<SqlOrgHierarchyReader> logger) : IOrgHierarchyReader
{
    private sealed class ChainRow
    {
        public int Depth { get; set; }
        public int OrganizationId { get; set; }
        public string? ManagerUserId { get; set; }
        public int? JobLevel { get; set; }
    }

    private const string ChainSql = """
        WITH DeptHierarchy AS (
            SELECT o.Id AS DeptId, o.ParentId, 0 AS Depth,
                   CAST(CONCAT('/', o.Id, '/') AS varchar(1000)) AS VisitedPath
            FROM org.Organization o
            WHERE o.Id = {0} AND o.IsDeleted = 0 AND o.IsActive = 1
            UNION ALL
            SELECT p.Id, p.ParentId, h.Depth + 1,
                   CAST(CONCAT(h.VisitedPath, p.Id, '/') AS varchar(1000))
            FROM org.Organization p
            INNER JOIN DeptHierarchy h ON p.Id = h.ParentId
            WHERE p.IsDeleted = 0 AND p.IsActive = 1
              AND CHARINDEX(CONCAT('/', p.Id, '/'), h.VisitedPath) = 0
        )
        SELECT h.Depth, h.DeptId AS OrganizationId, m.ManagerUserId, j.JobLevel
        FROM DeptHierarchy h
        LEFT JOIN wf.DeptManagers m ON m.OrganizationId = h.DeptId
        LEFT JOIN wf.UserJobLevels j ON j.UserId = m.ManagerUserId
        ORDER BY h.Depth
        OPTION (MAXRECURSION 32)
        """;

    public async Task<ManagerChain> GetManagerChainAsync(string userId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (!db.Database.IsRelational() || !Guid.TryParse(userId, out var userGuid)) return ManagerChain.Empty;

        var core = services.GetService(typeof(ICoreDbContext)) as ICoreDbContext;
        if (core is null) return ManagerChain.Empty;

        try
        {
            var labId = await core.UserLabMappings.AsNoTracking()
                .Where(m => m.UserId == userGuid && m.IsActive && m.AssignmentType == LabAssignmentType.Primary)
                .Select(m => (int?)m.LabId)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (labId is null) return ManagerChain.Empty;

            var rows = await db.Database.SqlQueryRaw<ChainRow>(ChainSql, labId.Value)
                .ToListAsync(ct).ConfigureAwait(false);

            var entries = rows.Where(r => !string.IsNullOrWhiteSpace(r.ManagerUserId))
                .Select(r => new ManagerChainEntry(r.Depth, r.OrganizationId, r.ManagerUserId ?? string.Empty, r.JobLevel))
                .ToList();
            return new ManagerChain(entries, rows.Select(r => r.OrganizationId).ToList());
        }
        catch (Microsoft.Data.SqlClient.SqlException ex)
        {
            logger.LogError(ex, "[WFL] 解析主管鏈失敗（UserId {UserId}）。", userId);
            return ManagerChain.Empty;
        }
    }

    public async Task<string?> GetDeptManagerAsync(int organizationId, CancellationToken ct = default) =>
        await db.DeptManagers.AsNoTracking()
            .Where(m => m.OrganizationId == organizationId)
            .Select(m => m.ManagerUserId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
}

/// <summary>以 ASP.NET Core Identity 實作的人員目錄（只回傳可登入的使用者）</summary>
public sealed class IdentityUserDirectory(UserManager<ApplicationUser> userManager) : IUserDirectory
{
    public async Task<IReadOnlyList<string>> GetUsersInRoleAsync(string roleName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roleName);
        ct.ThrowIfCancellationRequested();
        var members = await userManager.GetUsersInRoleAsync(roleName.Trim()).ConfigureAwait(false);
        return members.Where(m => !m.IsDeleted && m.CanLogin()).Select(m => m.Id.ToString()).ToList();
    }

    public async Task<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(IEnumerable<string> userIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        var guids = userIds.Select(id => Guid.TryParse(id, out var g) ? g : (Guid?)null)
            .Where(g => g is not null).Select(g => g!.Value).Distinct().ToList();
        if (guids.Count == 0) return new Dictionary<string, string>();

        var rows = await userManager.Users.AsNoTracking()
            .Where(u => guids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.ToDictionary(
            r => r.Id.ToString(),
            r => string.IsNullOrWhiteSpace(r.FullName) ? r.UserName ?? r.Id.ToString() : r.FullName,
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<string>> GetSystemAdminsAsync(CancellationToken ct = default)
    {
        var admins = await userManager.Users.AsNoTracking()
            .Where(u => u.IsSystemAdmin && !u.IsDeleted)
            .ToListAsync(ct).ConfigureAwait(false);
        return admins.Where(a => a.CanLogin()).Select(a => a.Id.ToString()).ToList();
    }

    public async Task<bool> IsActiveUserAsync(string userId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(userId, out var id)) return false;
        var user = await userManager.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct).ConfigureAwait(false);
        return user is not null && !user.IsDeleted && user.CanLogin();
    }
}
