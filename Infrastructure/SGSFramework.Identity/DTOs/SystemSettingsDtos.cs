using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace SGSFramework.Identity.DTOs
{
    /// <summary>
    /// 系統配置類別代碼（供 GetSettings / 異動紀錄查詢篩選）。
    /// 每個類別對應一筆 core.SystemSettings 的 Key，亦即異動紀錄的 SettingKey。
    /// </summary>
    public static class SystemSettingCategories
    {
        public const string Branding = "branding";
        public const string IdentityPolicy = "identity-policy";
        public const string RoleGovernance = "role-governance";
        public const string WorkflowGovernance = "workflow-governance";
        public const string Health = "health";

        /// <summary>類別代碼 → 異動紀錄 SettingKey</summary>
        public static IReadOnlyDictionary<string, string> KeyByCategory { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Branding] = "Branding",
            [IdentityPolicy] = "IdentityPolicy",
            [RoleGovernance] = SGSFramework.AuthTokenBucket.Services.RoleGovernanceSettingKeys.Key,
            [WorkflowGovernance] = SGSFramework.Core.Abstractions.Governance.WorkflowGovernanceSettingKeys.Key,
            [Health] = "Health"
        };

        /// <summary>嘗試正規化類別代碼；空白視為不篩選（回傳 true 且 category 為 null）</summary>
        public static bool TryNormalize(string? input, out string? category)
        {
            category = null;
            if (string.IsNullOrWhiteSpace(input)) return true;

            var trimmed = input.Trim();
            foreach (var name in KeyByCategory.Keys)
            {
                if (string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    category = name;
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 系統配置總覽（管理頁面使用）
    /// </summary>
    public sealed class SystemSettingsDto
    {
        public BrandingSettingsDto Branding { get; init; } = new();

        /// <summary>目前生效的 Identity 規則</summary>
        public IdentityPolicySettingsDto IdentityPolicy { get; init; } = new();

        /// <summary>appsettings / 程式啟動時的 Identity 預設規則，供「還原預設」使用</summary>
        public IdentityPolicySettingsDto IdentityPolicyDefaults { get; init; } = new();

        /// <summary>目前生效的角色權限審核設定</summary>
        public RoleGovernanceSettingsDto RoleGovernance { get; init; } = new();

        /// <summary>appsettings 中的角色權限審核預設值</summary>
        public RoleGovernanceSettingsDto RoleGovernanceDefaults { get; init; } = new();

        /// <summary>目前生效的專案管理 / 合約管理審批設定</summary>
        public WorkflowGovernanceSettingsDto WorkflowGovernance { get; init; } = new();

        /// <summary>appsettings 中的專案管理 / 合約管理審批預設值</summary>
        public WorkflowGovernanceSettingsDto WorkflowGovernanceDefaults { get; init; } = new();

        /// <summary>
        /// 指定 category 且該類別為唯讀（來自 appsettings 的 Option）時，目前生效的內容（敏感欄位已遮蔽）；其餘情況為 null。
        /// </summary>
        public System.Text.Json.Nodes.JsonObject? Effective { get; init; }

        /// <summary>
        /// 指定唯讀類別時，該類別各欄位的說明（鍵為欄位路徑，來自 core.SystemSettingFieldDescriptions；動態名稱以 * 表示）；其餘情況為空。
        /// </summary>
        public IReadOnlyDictionary<string, string> FieldDescriptions { get; init; } = new Dictionary<string, string>();

        /// <summary>目前生效的健康檢查參數</summary>
        public HealthSettingsDto Health { get; init; } = new();

        /// <summary>appsettings 中的健康檢查預設值</summary>
        public HealthSettingsDto HealthDefaults { get; init; } = new();

    }

    /// <summary>
    /// 專案管理（CR 變更單）與合約管理的審批設定。停用後採較寬鬆流程，並記錄於異動紀錄與稽核軌跡。
    /// </summary>
    public sealed class WorkflowGovernanceSettingsDto
    {
        /// <summary>合約核決是否落實職責分離（送審者不得核決自己送審的合約、同一人不得決定同週期兩個步驟）</summary>
        public bool ContractSeparationRequired { get; set; } = true;

        /// <summary>CR 變更單是否須 PM 與 Tech Lead 雙簽（停用時任一人簽核即完成內部簽核）</summary>
        public bool CrDualSignoffRequired { get; set; } = true;

        /// <summary>動態表單版本發佈是否須經他人核准（停用時送審即發佈）</summary>
        public bool DfmApprovalRequired { get; set; } = true;

        /// <summary>動態表單版本核准改走工作流程引擎（需安裝 SGS.Modules.WFL 並發佈 dfm.version.approval 流程）</summary>
        public bool DfmUseWorkflow { get; set; }

        /// <summary>規則變更（RUL）核准改走工作流程引擎</summary>
        public bool RulUseWorkflow { get; set; }

        /// <summary>PMS 合約核決改走工作流程引擎</summary>
        public bool PmsContractUseWorkflow { get; set; }

        /// <summary>PMS 變更單（CR）內部簽核改走工作流程引擎</summary>
        public bool PmsCrUseWorkflow { get; set; }

        /// <summary>QTN 報價審批改走工作流程引擎</summary>
        public bool QtnUseWorkflow { get; set; }

        /// <summary>REQ 需求基準三方會簽改走工作流程引擎（流程鍵 req.baseline.approval）</summary>
        public bool ReqUseWorkflow { get; set; }

        public DateTimeOffset? UpdatedAt { get; set; }

        public string? UpdatedBy { get; set; }

        /// <summary>
        /// （僅回應）所屬外掛模組已停用、已卸載或未安裝，因而不應顯示的欄位（camelCase 屬性名，例如 rulUseWorkflow）。
        /// 這些欄位的值僅為保留的既有值，前端應隱藏且不可修改；儲存時伺服器會忽略其傳入值。
        /// </summary>
        public List<string> UnavailableFields { get; set; } = [];
    }

    /// <summary>
    /// 健康檢查參數（匿名端點 /health/*）。儲存後立即生效；與 appsettings 預設相同時不保留自訂值。
    /// </summary>
    public sealed class HealthSettingsDto
    {
        /// <summary>單一探針逾時秒數（1~60）</summary>
        [Range(1, 60, ErrorMessage = "探針逾時秒數必須介於 1 到 60 之間。")]
        public int ProbeTimeoutSeconds { get; set; } = 3;

        /// <summary>探針結果快取秒數（0~60；0 = 不快取）</summary>
        [Range(0, 60, ErrorMessage = "健康狀態快取秒數必須介於 0 到 60 之間。")]
        public int CacheSeconds { get; set; } = 5;

        /// <summary>匿名端點每分鐘每來源 IP 最大請求數（10~6000）</summary>
        [Range(10, 6000, ErrorMessage = "每來源 IP 每分鐘請求上限必須介於 10 到 6000 之間。")]
        public int RateLimitPerMinute { get; set; } = 120;

        /// <summary>停用的探針名稱清單</summary>
        public List<string> DisabledProbes { get; set; } = [];

        public DateTimeOffset? UpdatedAt { get; set; }

        public string? UpdatedBy { get; set; }
    }

    /// <summary>
    /// 角色權限審核設定。停用時，角色權限變更與新建角色不需經雙重審批，儲存後直接生效（仍檢查職能分立 SoD）。
    /// </summary>
    public sealed class RoleGovernanceSettingsDto
    {
        /// <summary>權限變更是否須經審核（雙重審批 Maker-Checker）</summary>
        public bool RequireApproval { get; set; } = true;

        public DateTimeOffset? UpdatedAt { get; set; }

        public string? UpdatedBy { get; set; }

        /// <summary>（僅回應）停用審核時自動放行並套用的權限變更申請數</summary>
        public int ReleasedRequests { get; set; }

        /// <summary>（僅回應）停用審核時自動啟用的待審核新角色數</summary>
        public int ActivatedRoles { get; set; }

        /// <summary>（僅回應）無法自動放行的項目與原因（維持待審核）</summary>
        public List<string> ReleaseSkipped { get; set; } = [];
    }

    /// <summary>
    /// 外觀識別設定（Logo、系統標題）。登入頁未驗證即可讀取，請勿放入敏感資訊。
    /// </summary>
    public sealed class BrandingSettingsDto
    {
        [Required(AllowEmptyStrings = false, ErrorMessage = "系統標題不可為空。")]
        [StringLength(100, ErrorMessage = "系統標題長度不可超過 100 字。")]
        public string SystemTitle { get; set; } = string.Empty;

        /// <summary>系統次標題（顯示於登入頁標題下方）；null 或空白表示使用預設文字</summary>
        [StringLength(100, ErrorMessage = "系統次標題長度不可超過 100 字。")]
        public string? SystemSubtitle { get; set; }

        /// <summary>Logo 圖片 (data:image/...;base64,...)；null 表示使用系統預設圖示</summary>
        public string? LogoDataUrl { get; set; }

        public DateTimeOffset? UpdatedAt { get; set; }

        public string? UpdatedBy { get; set; }
    }

    /// <summary>
    /// Identity 安全規則（密碼規則 + 帳號鎖定），儲存後立即套用於 UserManager。
    /// </summary>
    public sealed class IdentityPolicySettingsDto
    {
        [Required]
        public PasswordPolicyDto Password { get; set; } = new();

        [Required]
        public LockoutPolicyDto Lockout { get; set; } = new();

        public DateTimeOffset? UpdatedAt { get; set; }

        public string? UpdatedBy { get; set; }
    }

    public sealed class PasswordPolicyDto
    {
        [Range(6, 128, ErrorMessage = "密碼最小長度必須介於 6 到 128 之間。")]
        public int RequiredLength { get; set; } = 8;

        [Range(1, 128, ErrorMessage = "相異字元數必須介於 1 到 128 之間。")]
        public int RequiredUniqueChars { get; set; } = 1;

        public bool RequireDigit { get; set; } = true;

        public bool RequireLowercase { get; set; } = true;

        public bool RequireUppercase { get; set; } = true;

        public bool RequireNonAlphanumeric { get; set; } = true;
    }

    public sealed class LockoutPolicyDto
    {
        /// <summary>新建立的帳號是否啟用登入失敗鎖定</summary>
        public bool AllowedForNewUsers { get; set; } = true;

        [Range(1, 20, ErrorMessage = "登入失敗次數上限必須介於 1 到 20 之間。")]
        public int MaxFailedAccessAttempts { get; set; } = 5;

        [Range(1, 1440, ErrorMessage = "鎖定時間必須介於 1 到 1440 分鐘之間。")]
        public int LockoutMinutes { get; set; } = 15;
    }

    /// <summary>
    /// 系統配置異動歷程
    /// </summary>
    public sealed class SystemSettingVersionsDto
    {
        /// <summary>類別代碼 → 版本資訊（類別代碼見 <see cref="SystemSettingCategories"/>）</summary>
        public IReadOnlyDictionary<string, SystemSettingVersionItemDto> Versions { get; init; } = new Dictionary<string, SystemSettingVersionItemDto>();
    }

    /// <summary>單一配置類別的版本</summary>
    public sealed class SystemSettingVersionItemDto
    {
        /// <summary>版本（最新異動的 Unix 毫秒時間戳；0 表示從未異動）</summary>
        public long Version { get; init; }

        public DateTimeOffset? UpdatedAt { get; init; }

        /// <summary>
        /// 所屬外掛模組不可用而不應顯示的欄位（camelCase）；模組卸載 / 裝回時此清單改變，
        /// 前端應視為「該類別需重新載入」（與 version 變動同等處理）。
        /// </summary>
        public IReadOnlyList<string> UnavailableFields { get; init; } = [];
    }

    public sealed class SystemSettingChangeLogDto
    {
        public Guid Id { get; init; }
        public string SettingKey { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
        public string? ActorName { get; init; }
        public string? ClientIp { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
    }
}


namespace SGSFramework.Identity.DTOs
{
    /// <summary>配置類別的欄位資訊（類別目錄用）</summary>
    public sealed class SystemSettingFieldInfoDto
    {
        public string Name { get; init; } = string.Empty;

        /// <summary>欄位所屬模組；null 表示核心</summary>
        public string? OwnerModule { get; init; }

        public bool Sensitive { get; init; }

        /// <summary>所屬模組是否可用（false 時前端應隱藏）</summary>
        public bool Available { get; init; } = true;
    }

    /// <summary>
    /// 系統配置類別目錄項目：前端依此得知「有哪些類別、對應 appsettings 哪一段、誰擁有、能否編輯」。
    /// 只列出所屬模組已載入且啟用的類別。
    /// </summary>
    public sealed class SystemSettingCategoryInfoDto
    {
        public string Code { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;

        /// <summary>擁有此類別的外掛模組；null 表示核心配置</summary>
        public string? OwnerModule { get; init; }

        /// <summary>對應的 appsettings 區段路徑；無則為 null</summary>
        public string? ConfigSection { get; init; }

        /// <summary>appsettings | database | appsettings+database</summary>
        public string Source { get; init; } = "appsettings";

        public bool Editable { get; init; }

        /// <summary>專屬端點（相對於 /api/v1）；null 表示由 system-settings 端點提供</summary>
        public string? Endpoint { get; init; }

        public long Version { get; init; }

        public DateTimeOffset? UpdatedAt { get; init; }

        public IReadOnlyList<string> UnavailableFields { get; init; } = [];

        public IReadOnlyList<SystemSettingFieldInfoDto> Fields { get; init; } = [];
    }

    public sealed class SystemSettingCategoriesDto
    {
        public IReadOnlyList<SystemSettingCategoryInfoDto> Categories { get; init; } = [];
    }
}
