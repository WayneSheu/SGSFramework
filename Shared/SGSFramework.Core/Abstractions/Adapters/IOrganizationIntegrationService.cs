using SGSFramework.Core.DTOs;

namespace SGSFramework.Core.Abstractions.Adapters;


/// <summary>
/// 跨模組傳遞之組織/實驗室資料契約 (包含主實驗室標籤與啟用狀態)
/// </summary>
public record OrganizationInfoContract
{
    public int Id { get; init; }
    public Guid TenantLabId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string NodePathString { get; init; } = string.Empty;
    public int HierarchyLevel { get; init; }
    public bool IsPrimary { get; init; }

    /// <summary>歸屬類別（主要 / 兼任 / 支援）；非由人事歸屬取得者為 null</summary>
    public SGSFramework.Core.Abstractions.Entities.Identities.LabAssignmentType? AssignmentType { get; init; }

    /// <summary>歸屬生效日；支援類別即支援起日</summary>
    public DateTimeOffset? EffectiveDate { get; init; }

    /// <summary>歸屬失效日；null 代表無期限。支援類別即支援迄日（當天結束）</summary>
    public DateTimeOffset? ExpiryDate { get; init; }
    public bool IsActive { get; init; } = true;
    public int? ParentLabId { get; init; }
    public Guid? ParentTenantLabId { get; init; }
    public string? ParentLabCode { get; init; }
    public string? ParentLabName { get; init; }
}

/// <summary>
/// 跨模組組織資料整合服務介面 (防腐層適配器 Adapter)
/// </summary>
public interface IOrganizationIntegrationService
{
    /// <summary>
    /// 獲取單一組織節點資訊
    /// </summary>
    Task<OrganizationInfoContract?> GetOrganizationByIdAsync(
        Guid orgId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 驗證目標組織是否在使用者的管轄/存取組織階層範疇內
    /// </summary>
    Task<bool> IsInUserScopeAsync(
        string userId,
        Guid targetOrgId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 獲取使用者有權存取的所有組織節點清單
    /// </summary>
    Task<List<OrganizationInfoContract>> GetUserAccessibleOrganizationsAsync(
        string userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 獲取使用者在指定實驗室的權限設定檔
    /// </summary>
    Task<UserPermissionProfileDto?> GetUserLabProfileAsync(
        string userId,
        Guid targetLabId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 獲取全系統所有未刪除且有效的區域實驗室/組織 (專供系統管理員特權開路呼叫)
    /// </summary>
    Task<List<OrganizationInfoContract>> GetAllActiveOrganizationsAsync(
        CancellationToken cancellationToken = default);
    
    /// <summary>
    /// 獲取全系統所有未刪除且有效的區域實驗室/組織 (專供系統管理員特權開路呼叫)
    /// </summary>
    /// <param name="laboratoryParent"></param>
    /// <param name="regionalLaboratoryCode"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task<List<Guid>> GetFilteredUserIdsAsync(string? laboratoryParent, string? regionalLaboratoryCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// 取得「全區成員」：與該使用者歸屬同一上層類別（例：ME）底下任一區域實驗室的所有使用者 Id，永遠包含自己。
    /// </summary>
    Task<List<Guid>> GetMemberUserIdsAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 取得「同一區域實驗室的成員」：與該使用者歸屬同一區域實驗室（TenantLabId）的所有使用者 Id，永遠包含自己。
    /// </summary>
    Task<List<Guid>> GetRegionMemberUserIdsAsync(string userId, CancellationToken cancellationToken = default);

    

}