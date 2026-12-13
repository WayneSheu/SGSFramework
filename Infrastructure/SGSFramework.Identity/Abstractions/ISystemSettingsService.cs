using SGSFramework.Identity.DTOs;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.Identity.Abstractions
{
    /// <summary>
    /// 系統配置管理服務（外觀識別、Identity 密碼與鎖定規則）
    /// </summary>
    public interface ISystemSettingsService
    {
        /// <summary>
        /// 取得系統配置（含 Identity 預設值）。
        /// <paramref name="category"/> 為 null / 空白時回傳全部；指定類別時僅填入該類別的區段（見 <see cref="SystemSettingCategories"/>），其餘區段維持預設空值。
        /// </summary>
        /// <exception cref="System.ArgumentException">類別代碼不存在</exception>
        Task<SystemSettingsDto> GetSettingsAsync(string? category = null, CancellationToken cancellationToken = default);

        /// <summary>取得外觀識別設定（快取，供登入頁與 Layout 使用）</summary>
        Task<BrandingSettingsDto> GetBrandingAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 更新外觀識別設定
        /// </summary>
        /// <exception cref="System.ArgumentException">Logo 格式或大小不符規定</exception>
        Task<BrandingSettingsDto> UpdateBrandingAsync(BrandingSettingsDto branding, string? clientIp, CancellationToken cancellationToken = default);

        /// <summary>
        /// 更新 Identity 密碼與鎖定規則，儲存後立即生效
        /// </summary>
        /// <exception cref="System.ArgumentException">規則組合無效</exception>
        Task<IdentityPolicySettingsDto> UpdateIdentityPolicyAsync(IdentityPolicySettingsDto policy, string? clientIp, CancellationToken cancellationToken = default);

        /// <summary>
        /// 更新角色權限審核設定（停用後權限變更不需審核），儲存後立即生效
        /// </summary>
        Task<RoleGovernanceSettingsDto> UpdateRoleGovernanceAsync(RoleGovernanceSettingsDto settings, string? clientIp, CancellationToken cancellationToken = default);

        /// <summary>
        /// 更新專案管理（CR 雙簽）與合約管理（核決職責分離）的審批設定，儲存後立即生效
        /// </summary>
        Task<WorkflowGovernanceSettingsDto> UpdateWorkflowGovernanceAsync(WorkflowGovernanceSettingsDto settings, string? clientIp, CancellationToken cancellationToken = default);

        /// <summary>取得系統配置異動歷程（新到舊）；可依類別篩選（null / 空白為全部）</summary>
        /// <exception cref="System.ArgumentException">類別代碼不存在</exception>
        Task<IReadOnlyList<SystemSettingChangeLogDto>> GetChangeLogsAsync(int take, string? category = null, CancellationToken cancellationToken = default);
    }
}
