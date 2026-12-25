#nullable enable

namespace SGSFramework.AuthTokenBucket.Services;

/// <summary>區域實驗室成員（UserLabMapping）</summary>
public sealed record LabMemberDto(
    string UserId,
    string UserName,
    string FullName,
    string? EmployeeNo,
    string? Email,
    bool IsPrimary,
    string? JobTitle,
    DateTimeOffset EffectiveDate,
    DateTimeOffset? ExpiryDate,
    bool IsActive,
    bool IsManager);

/// <summary>區域實驗室名錄：主管與成員</summary>
public sealed record LabDirectoryDto(
    Guid TenantLabId,
    string? ManagerUserId,
    string? ManagerName,
    string? ManagerEmail,
    DateTimeOffset? ManagerUpdatedAt,
    string? ManagerUpdatedBy,
    IReadOnlyList<LabMemberDto> Members);

/// <summary>
/// 區域實驗室名錄服務契約（實作位於 Identity）。契約放在 AuthTokenBucket，
/// 讓 ORG 外掛模組的控制器不必反向依賴 Identity。
/// </summary>
public interface ILabDirectoryService
{
    Task<LabDirectoryDto> GetAsync(Guid tenantLabId, CancellationToken cancellationToken = default);

    /// <summary>設定或清除（userId 為 null）區域實驗室主管</summary>
    Task<(bool Succeeded, string Message)> SetManagerAsync(Guid tenantLabId, Guid? userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// 實驗室專屬角色的適用實驗室維護契約（實作為 RoleManagementService）；
/// 與泛型的 IRoleManagementService 分開，供外掛模組注入。
/// </summary>
public interface IRoleLabScopeService
{
    /// <summary>
    /// 將區域實驗室加入或移出實驗室專屬角色的適用範圍（由實驗室管理端指派）。
    /// 僅限實驗室專屬角色；已鎖定或系統內建角色不可調整；至少須保留一個實驗室。
    /// </summary>
    Task<(bool Succeeded, string Message)> SetRoleLabScopeAsync(
        string roleId,
        Guid tenantLabId,
        bool assign,
        CancellationToken cancellationToken = default);
}
