using System.Text.Json;
using System.Text.Json.Nodes;
using SGSFramework.Core.SystemSettings;
using SGSFramework.Identity.DTOs;

namespace SGSFramework.Identity.Services
{
    /// <summary>
    /// 由 system-settings 端點專屬處理的類別宣告（內容由 <see cref="SystemSettingsService"/> 提供，不經 Option 反射）。
    /// 類別與欄位歸屬以宣告方式描述，新增外掛配置時只需在該模組登錄，不必修改這裡。
    /// </summary>
    public sealed class SettingCategoryDeclaration(
        string code,
        string title,
        string? ownerModule,
        string? configSection,
        SystemSettingSource source,
        IReadOnlyList<SystemSettingFieldDescriptor>? fields = null) : ISystemSettingCategoryContributor
    {
        public string Code { get; } = code;
        public string Title { get; } = title;
        public string? OwnerModule { get; } = ownerModule;
        public string? ConfigSection { get; } = configSection;
        public SystemSettingSource Source { get; } = source;
        public bool Editable => true;
        public string? Endpoint => null;
        public IReadOnlyList<SystemSettingFieldDescriptor> Fields { get; } = fields ?? [];

        public Task<JsonObject?> GetEffectiveAsync(CancellationToken cancellationToken = default) => Task.FromResult<JsonObject?>(null);
    }

    /// <summary>核心系統配置類別（外觀識別、密碼與鎖定、角色審核）與審批類別的欄位歸屬宣告</summary>
    public static class BuiltInSettingCategories
    {
        public const string PmsModule = "SGS.Modules.PMS";
        public const string DfmModule = "SGS.Modules.DFM";
        public const string RulModule = "SGS.Modules.RUL";
        public const string QtnModule = "SGS.Modules.QTN";
        public const string ReqModule = "SGS.Modules.REQ";

        private static string Camel(string propertyName) => JsonNamingPolicy.CamelCase.ConvertName(propertyName);

        public static IReadOnlyList<ISystemSettingCategoryContributor> Create() =>
        [
            new SettingCategoryDeclaration(SystemSettingCategories.Branding, "外觀識別", null, null, SystemSettingSource.Database),
            new SettingCategoryDeclaration(SystemSettingCategories.IdentityPolicy, "密碼與帳號鎖定", null,
                "PersistentSettings:IdentitySettings", SystemSettingSource.AppSettingsAndDatabase),
            new SettingCategoryDeclaration(SystemSettingCategories.RoleGovernance, "角色權限審核", null,
                "RoleGovernance", SystemSettingSource.AppSettingsAndDatabase),
            new SettingCategoryDeclaration(SystemSettingCategories.Health, "健康檢查", null,
                "Health", SystemSettingSource.AppSettingsAndDatabase),
            // 審批類別橫跨多個外掛模組：欄位各自宣告所屬模組，某模組不可用時只隱藏該模組的欄位
            new SettingCategoryDeclaration(SystemSettingCategories.WorkflowGovernance, "專案、合約與表單審批", null,
                "PmsGovernance", SystemSettingSource.AppSettingsAndDatabase,
            [
                new(Camel(nameof(WorkflowGovernanceSettingsDto.ContractSeparationRequired)), PmsModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.CrDualSignoffRequired)), PmsModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.PmsContractUseWorkflow)), PmsModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.PmsCrUseWorkflow)), PmsModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.DfmApprovalRequired)), DfmModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.DfmUseWorkflow)), DfmModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.RulUseWorkflow)), RulModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.QtnUseWorkflow)), QtnModule),
                new(Camel(nameof(WorkflowGovernanceSettingsDto.ReqUseWorkflow)), ReqModule)
            ])
        ];
    }
}
