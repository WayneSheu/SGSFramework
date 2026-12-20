using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.SystemSettings;
using SGSFramework.Core.Abstractions.Governance;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.SystemSettings;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.DTOs;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SGSFramework.Identity.Services
{
    /// <summary>
    /// 系統配置管理服務實作：設定持久化於 core.SystemSettings，每次異動寫入 core.SystemSettingChangeLogs，
    /// 並透過 SignalR 廣播通知所有前端重新載入。
    /// </summary>
    public sealed partial class SystemSettingsService(
        DbContext dbContext,
        IMemoryCache cache,
        ICurrentUserService currentUserService,
        IPermissionChangeNotifier permissionChangeNotifier,
        IModuleStatusReader moduleStatusReader,
        ISystemSettingCategoryCatalog categoryCatalog,
        IdentityPolicyRuntime identityPolicyRuntime,
        IRoleGovernanceService roleGovernanceService,
        HealthSettingsRuntime healthSettingsRuntime,
        SGSFramework.Core.Abstractions.Governance.IWorkflowGovernanceSettings workflowGovernanceSettings,
        TimeProvider timeProvider,
        ILogger<SystemSettingsService> logger) : ISystemSettingsService
    {
        /// <summary>未自訂時的預設系統標題</summary>
        public const string DefaultSystemTitle = "PhysLIMS 實驗室資訊管理系統";

        /// <summary>未自訂時的預設系統次標題（登入頁標題下方）</summary>
        public const string DefaultSystemSubtitle = "企業級身份驗證中心";

        /// <summary>Logo 圖檔大小上限 (解碼後位元組)</summary>
        public const int MaxLogoBytes = 256 * 1024;

        private const string BrandingCacheKey = "system-settings:branding";
        private static readonly TimeSpan BrandingCacheDuration = TimeSpan.FromMinutes(10);

        private readonly DbContext _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        private readonly IMemoryCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        private readonly ICurrentUserService _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        private readonly IPermissionChangeNotifier _permissionChangeNotifier = permissionChangeNotifier ?? throw new ArgumentNullException(nameof(permissionChangeNotifier));
        private readonly IModuleStatusReader _moduleStatus = moduleStatusReader ?? throw new ArgumentNullException(nameof(moduleStatusReader));
        private readonly ISystemSettingCategoryCatalog _catalog = categoryCatalog ?? throw new ArgumentNullException(nameof(categoryCatalog));
        private readonly IdentityPolicyRuntime _identityPolicyRuntime = identityPolicyRuntime ?? throw new ArgumentNullException(nameof(identityPolicyRuntime));
        private readonly HealthSettingsRuntime _healthRuntime = healthSettingsRuntime ?? throw new ArgumentNullException(nameof(healthSettingsRuntime));
        private readonly IRoleGovernanceService _roleGovernanceService = roleGovernanceService ?? throw new ArgumentNullException(nameof(roleGovernanceService));
        private readonly SGSFramework.Core.Abstractions.Governance.IWorkflowGovernanceSettings _workflowGovernance = workflowGovernanceSettings ?? throw new ArgumentNullException(nameof(workflowGovernanceSettings));
        private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        private readonly ILogger<SystemSettingsService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        [GeneratedRegex(@"^data:image/(png|jpeg|gif|webp|svg\+xml);base64,([A-Za-z0-9+/]+={0,2})$", RegexOptions.CultureInvariant)]
        private static partial Regex LogoDataUrlRegex();

        public async Task<SystemSettingsDto> GetSettingsAsync(string? category = null, CancellationToken cancellationToken = default)
        {
            // 以類別目錄驗證：未登錄 → 400（列出有效代碼）；所屬模組未安裝 / 已停用 / 已卸載 → 400
            var normalized = await ResolveCategoryAsync(category, cancellationToken);
            var availableCategories = await _catalog.GetAvailableAsync(cancellationToken);

            // category 為 null 時全部載入；指定類別時僅查詢該類別，其餘區段維持預設空值
            bool Wants(string name) => normalized is null || string.Equals(normalized, name, StringComparison.OrdinalIgnoreCase);

            var branding = new BrandingSettingsDto();
            var identityPolicy = new IdentityPolicySettingsDto();
            var identityDefaults = new IdentityPolicySettingsDto();
            var roleGovernance = new RoleGovernanceSettingsDto();
            var roleGovernanceDefaults = new RoleGovernanceSettingsDto();
            var workflow = new WorkflowGovernanceSettingsDto();
            var workflowDefaults = new WorkflowGovernanceSettingsDto();
            var health = new HealthSettingsDto();
            var healthDefaults = new HealthSettingsDto();

            if (Wants(SystemSettingCategories.Branding))
            {
                branding = await GetBrandingAsync(cancellationToken);
            }

            if (Wants(SystemSettingCategories.IdentityPolicy))
            {
                var identityRow = await FindAsync(SystemSettingKeys.IdentityPolicy, tracking: false, cancellationToken);
                identityPolicy = _identityPolicyRuntime.Current;
                identityPolicy.UpdatedAt = identityRow?.UpdatedAt;
                identityPolicy.UpdatedBy = identityRow?.UpdatedByName;
                identityDefaults = _identityPolicyRuntime.Defaults;
            }

            if (Wants(SystemSettingCategories.RoleGovernance))
            {
                var governanceRow = await FindAsync(SystemSettingKeys.RoleGovernance, tracking: false, cancellationToken);
                roleGovernance = new RoleGovernanceSettingsDto
                {
                    RequireApproval = await _roleGovernanceService.IsApprovalRequiredAsync(cancellationToken),
                    UpdatedAt = governanceRow?.UpdatedAt,
                    UpdatedBy = governanceRow?.UpdatedByName
                };
                roleGovernanceDefaults = new RoleGovernanceSettingsDto { RequireApproval = _roleGovernanceService.DefaultRequireApproval };
            }

            if (Wants(SystemSettingCategories.WorkflowGovernance))
            {
                var workflowRow = await FindAsync(SystemSettingKeys.WorkflowGovernance, tracking: false, cancellationToken);
                workflow = new WorkflowGovernanceSettingsDto
                {
                    ContractSeparationRequired = await _workflowGovernance.IsContractSeparationRequiredAsync(cancellationToken),
                    CrDualSignoffRequired = await _workflowGovernance.IsCrDualSignoffRequiredAsync(cancellationToken),
                    DfmApprovalRequired = await _workflowGovernance.IsDfmApprovalRequiredAsync(cancellationToken),
                    DfmUseWorkflow = await _workflowGovernance.IsDfmWorkflowEnabledAsync(cancellationToken),
                    RulUseWorkflow = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.Rul, cancellationToken),
                    PmsContractUseWorkflow = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.PmsContract, cancellationToken),
                    PmsCrUseWorkflow = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.PmsCr, cancellationToken),
                    QtnUseWorkflow = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.Qtn, cancellationToken),
                    ReqUseWorkflow = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.Req, cancellationToken),
                    UpdatedAt = workflowRow?.UpdatedAt,
                    UpdatedBy = workflowRow?.UpdatedByName,
                    // 類別整體不可用（所有擁有模組皆未啟用）時 availableCategories 不含它，
                    // 必須直接評估才能回報全部欄位不可用，否則前端會誤顯示所有卡片
                    UnavailableFields = [.. (await _catalog.GetAvailabilityAsync(SystemSettingCategories.WorkflowGovernance, cancellationToken)).UnavailableFields]
                };
                workflowDefaults = new WorkflowGovernanceSettingsDto
                {
                    ContractSeparationRequired = _workflowGovernance.DefaultContractSeparationRequired,
                    CrDualSignoffRequired = _workflowGovernance.DefaultCrDualSignoffRequired,
                    DfmApprovalRequired = _workflowGovernance.DefaultDfmApprovalRequired,
                    DfmUseWorkflow = _workflowGovernance.DefaultDfmWorkflowEnabled
                };
            }

            if (Wants(SystemSettingCategories.Health))
            {
                var healthRow = await FindAsync(SystemSettingKeys.Health, tracking: false, cancellationToken);
                health = _healthRuntime.Current;
                health.UpdatedAt = healthRow?.UpdatedAt;
                health.UpdatedBy = healthRow?.UpdatedByName;
                healthDefaults = _healthRuntime.Defaults;
            }

            // 唯讀類別（appsettings Option）：回傳目前生效內容（敏感欄位已遮蔽）；由專屬服務提供者回傳 null
            System.Text.Json.Nodes.JsonObject? effective = null;
            IReadOnlyDictionary<string, string> fieldDescriptions = new Dictionary<string, string>();
            if (normalized is not null)
            {
                var contributor = availableCategories
                    .FirstOrDefault(a => string.Equals(a.Contributor?.Code, normalized, StringComparison.OrdinalIgnoreCase))?.Contributor;
                if (contributor is { Editable: false })
                {
                    effective = await contributor.GetEffectiveAsync(cancellationToken);
                    fieldDescriptions = await _dbContext.Set<SystemSettingFieldDescription>()
                        .AsNoTracking()
                        .Where(d => d.CategoryCode == contributor.Code)
                        .ToDictionaryAsync(d => d.FieldPath, d => d.Description, StringComparer.OrdinalIgnoreCase, cancellationToken);
                }
            }

            return new SystemSettingsDto
            {
                Effective = effective,
                FieldDescriptions = fieldDescriptions,
                Health = health,
                HealthDefaults = healthDefaults,
                Branding = branding,
                IdentityPolicy = identityPolicy,
                IdentityPolicyDefaults = identityDefaults,
                RoleGovernance = roleGovernance,
                RoleGovernanceDefaults = roleGovernanceDefaults,
                WorkflowGovernance = workflow,
                WorkflowGovernanceDefaults = workflowDefaults
            };
        }

        /// <summary>
        /// 驗證並正規化類別代碼；空白代表不篩選（回傳 null）。
        /// </summary>
        /// <exception cref="ArgumentException">類別未登錄，或所屬模組不可用</exception>
        private async Task<string?> ResolveCategoryAsync(string? category, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(category)) return null;

            var availability = await _catalog.GetAvailabilityAsync(category, cancellationToken);
            if (!availability.Registered)
            {
                throw new ArgumentException($"不支援的系統配置類別：{category}。有效類別：{string.Join('、', _catalog.RegisteredCodes)}。", nameof(category));
            }

            if (!availability.Available)
            {
                throw new ArgumentException($"系統配置類別目前不可用（所屬模組未安裝、已停用或已卸載）：{availability.Contributor!.Code}。", nameof(category));
            }

            return availability.Contributor!.Code;
        }

        public async Task<RoleGovernanceSettingsDto> UpdateRoleGovernanceAsync(RoleGovernanceSettingsDto settings, string? clientIp, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(settings);

            var previous = await _roleGovernanceService.IsApprovalRequiredAsync(cancellationToken);
            var defaultValue = _roleGovernanceService.DefaultRequireApproval;
            var changes = new List<string>();
            RoleGovernanceReleaseResult? release = null;

            if (previous != settings.RequireApproval)
            {
                changes.Add($"角色權限變更須經審核：{Format(previous)} → {Format(settings.RequireApproval)}");
                if (!settings.RequireApproval)
                {
                    changes.Add("已停用審核：權限變更與新建角色將直接生效（仍檢查職能分立 SoD）");
                }
            }

            // 與 appsettings 預設相同時不保留自訂設定，讓 appsettings 持續作為預設來源
            var isDefault = settings.RequireApproval == defaultValue;
            var hasRow = await FindAsync(SystemSettingKeys.RoleGovernance, tracking: false, cancellationToken) is not null;

            if (changes.Count == 0)
            {
                if (isDefault && hasRow)
                {
                    await SaveAsync<RoleGovernanceSettingValue>(SystemSettingKeys.RoleGovernance, null, changes, clientIp, cancellationToken);
                }
            }
            else
            {
                if (isDefault) changes.Add("已恢復為 appsettings 預設值");

                // 由啟用改為停用：先自動放行既有待審項目（權限變更申請、待審核的新角色），明細一併記入異動紀錄
                if (previous && !settings.RequireApproval)
                {
                    release = await _roleGovernanceService.ReleasePendingAsync(cancellationToken);
                    _logger.LogInformation("停用角色權限審核，自動放行 {Requests} 筆權限變更申請、啟用 {Roles} 個新角色，{Skipped} 項未能放行。",
                        release.ApprovedRequests, release.ActivatedRoles, release.Skipped.Count);

                    changes.Add(release.ApprovedRequests == 0
                        ? "自動放行權限變更申請：無"
                        : $"自動放行權限變更申請 {release.ApprovedRequests} 筆：{string.Join("、", release.ApprovedItems)}");
                    changes.Add(release.ActivatedRoles == 0
                        ? "自動啟用待審核新角色：無"
                        : $"自動啟用待審核新角色 {release.ActivatedRoles} 個：{string.Join("、", release.ActivatedItems)}");
                    if (release.Skipped.Count > 0)
                    {
                        changes.Add($"未能放行 {release.Skipped.Count} 項（維持待審核）：{string.Join("、", release.Skipped.Select(s => s.TrimEnd('。')))}");
                    }
                }

                await SaveAsync(SystemSettingKeys.RoleGovernance,
                    isDefault ? null : new RoleGovernanceSettingValue(settings.RequireApproval),
                    changes, clientIp, cancellationToken);

                _logger.LogInformation("角色權限審核設定已更新並立即生效：{Changes}", string.Join("；", changes));

                await BroadcastAsync(SystemSettingCategories.RoleGovernance, cancellationToken);
            }

            var row = await FindAsync(SystemSettingKeys.RoleGovernance, tracking: false, cancellationToken);
            return new RoleGovernanceSettingsDto
            {
                RequireApproval = settings.RequireApproval,
                UpdatedAt = row?.UpdatedAt,
                UpdatedBy = row?.UpdatedByName,
                ReleasedRequests = release?.ApprovedRequests ?? 0,
                ActivatedRoles = release?.ActivatedRoles ?? 0,
                ReleaseSkipped = release?.Skipped.ToList() ?? []
            };
        }

        public async Task<WorkflowGovernanceSettingsDto> UpdateWorkflowGovernanceAsync(WorkflowGovernanceSettingsDto settings, string? clientIp, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(settings);

            // 外掛模組專屬欄位：所屬模組不可用時，該欄位不可修改（保留既有值，模組裝回後設定仍在）
            var availability = await _catalog.GetAvailabilityAsync(SystemSettingCategories.WorkflowGovernance, cancellationToken);
            if (!availability.Available)
            {
                throw new ArgumentException($"系統配置類別目前不可用（所屬模組未安裝、已停用或已卸載）：{SystemSettingCategories.WorkflowGovernance}。");
            }
            var unavailable = availability.UnavailableFields.ToHashSet(StringComparer.Ordinal);

            var previousSeparation = await _workflowGovernance.IsContractSeparationRequiredAsync(cancellationToken);
            var previousDual = await _workflowGovernance.IsCrDualSignoffRequiredAsync(cancellationToken);
            var previousDfm = await _workflowGovernance.IsDfmApprovalRequiredAsync(cancellationToken);
            var previousDfmWorkflow = await _workflowGovernance.IsDfmWorkflowEnabledAsync(cancellationToken);
            var previousModules = new Dictionary<string, bool>
            {
                [WorkflowModuleKeys.Rul] = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.Rul, cancellationToken),
                [WorkflowModuleKeys.PmsContract] = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.PmsContract, cancellationToken),
                [WorkflowModuleKeys.PmsCr] = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.PmsCr, cancellationToken),
                [WorkflowModuleKeys.Qtn] = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.Qtn, cancellationToken),
                [WorkflowModuleKeys.Req] = await _workflowGovernance.IsWorkflowEnabledAsync(WorkflowModuleKeys.Req, cancellationToken)
            };
            // 以既有值取代不可用欄位的傳入值：不影響 changes、isDefault 判斷與儲存內容
            bool Keep(string property, bool incoming, bool previous) =>
                unavailable.Contains(System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(property)) ? previous : incoming;

            settings = new WorkflowGovernanceSettingsDto
            {
                ContractSeparationRequired = Keep(nameof(settings.ContractSeparationRequired), settings.ContractSeparationRequired, previousSeparation),
                CrDualSignoffRequired = Keep(nameof(settings.CrDualSignoffRequired), settings.CrDualSignoffRequired, previousDual),
                DfmApprovalRequired = Keep(nameof(settings.DfmApprovalRequired), settings.DfmApprovalRequired, previousDfm),
                DfmUseWorkflow = Keep(nameof(settings.DfmUseWorkflow), settings.DfmUseWorkflow, previousDfmWorkflow),
                RulUseWorkflow = Keep(nameof(settings.RulUseWorkflow), settings.RulUseWorkflow, previousModules[WorkflowModuleKeys.Rul]),
                PmsContractUseWorkflow = Keep(nameof(settings.PmsContractUseWorkflow), settings.PmsContractUseWorkflow, previousModules[WorkflowModuleKeys.PmsContract]),
                PmsCrUseWorkflow = Keep(nameof(settings.PmsCrUseWorkflow), settings.PmsCrUseWorkflow, previousModules[WorkflowModuleKeys.PmsCr]),
                QtnUseWorkflow = Keep(nameof(settings.QtnUseWorkflow), settings.QtnUseWorkflow, previousModules[WorkflowModuleKeys.Qtn]),
                ReqUseWorkflow = Keep(nameof(settings.ReqUseWorkflow), settings.ReqUseWorkflow, previousModules[WorkflowModuleKeys.Req])
            };

            var nextModules = new Dictionary<string, bool>
            {
                [WorkflowModuleKeys.Rul] = settings.RulUseWorkflow,
                [WorkflowModuleKeys.PmsContract] = settings.PmsContractUseWorkflow,
                [WorkflowModuleKeys.PmsCr] = settings.PmsCrUseWorkflow,
                [WorkflowModuleKeys.Qtn] = settings.QtnUseWorkflow,
                [WorkflowModuleKeys.Req] = settings.ReqUseWorkflow
            };
            var moduleLabels = new Dictionary<string, string>
            {
                [WorkflowModuleKeys.Rul] = "規則變更核准", [WorkflowModuleKeys.PmsContract] = "PMS 合約核決",
                [WorkflowModuleKeys.PmsCr] = "PMS 變更單內部簽核", [WorkflowModuleKeys.Qtn] = "QTN 報價審批",
                [WorkflowModuleKeys.Req] = "REQ 需求基準會簽"
            };
            var changes = new List<string>();

            foreach (var (key, label) in moduleLabels)
            {
                if (previousModules[key] != nextModules[key])
                    changes.Add($"{label}走工作流程：{Format(previousModules[key])} → {Format(nextModules[key])}（僅影響之後的送審，在途單據依原方式完成）");
            }

            if (previousSeparation != settings.ContractSeparationRequired)
            {
                changes.Add($"合約核決職責分離：{Format(previousSeparation)} → {Format(settings.ContractSeparationRequired)}");
                if (!settings.ContractSeparationRequired)
                {
                    changes.Add("已停用合約職責分離：送審者可核決自己送審的合約、同一人可決定同週期多個步驟（仍須依序完成核決步驟）");
                }
            }

            if (previousDual != settings.CrDualSignoffRequired)
            {
                changes.Add($"CR 須 PM 與 Tech Lead 雙簽：{Format(previousDual)} → {Format(settings.CrDualSignoffRequired)}");
                if (!settings.CrDualSignoffRequired)
                {
                    changes.Add("已停用 CR 雙簽：內部簽核只需 PM 或 Tech Lead 任一人簽核（客戶 CR 仍須客戶簽核）");
                }
            }

            if (previousDfm != settings.DfmApprovalRequired)
            {
                changes.Add($"動態表單版本須核准：{Format(previousDfm)} → {Format(settings.DfmApprovalRequired)}");
                if (!settings.DfmApprovalRequired)
                {
                    changes.Add("已停用動態表單版本核准：設計者送審即發佈（既有待審版本仍須核准或撤回）");
                }
            }

            if (previousDfmWorkflow != settings.DfmUseWorkflow)
            {
                changes.Add($"動態表單核准走工作流程：{Format(previousDfmWorkflow)} → {Format(settings.DfmUseWorkflow)}（僅影響之後的送審，在途版本依原方式完成）");
            }

            // 與 appsettings 預設相同時不保留自訂設定，讓 appsettings 持續作為預設來源
            var isDefault = settings.ContractSeparationRequired == _workflowGovernance.DefaultContractSeparationRequired &&
                            settings.CrDualSignoffRequired == _workflowGovernance.DefaultCrDualSignoffRequired &&
                            settings.DfmApprovalRequired == _workflowGovernance.DefaultDfmApprovalRequired &&
                            settings.DfmUseWorkflow == _workflowGovernance.DefaultDfmWorkflowEnabled &&
                            nextModules.Values.All(v => !v);
            var hasRow = await FindAsync(SystemSettingKeys.WorkflowGovernance, tracking: false, cancellationToken) is not null;

            if (changes.Count == 0)
            {
                if (isDefault && hasRow)
                {
                    await SaveAsync<SGSFramework.Core.Abstractions.Governance.WorkflowGovernanceSettingValue>(
                        SystemSettingKeys.WorkflowGovernance, null, changes, clientIp, cancellationToken);
                }
            }
            else
            {
                if (isDefault) changes.Add("已恢復為 appsettings 預設值");

                await SaveAsync(SystemSettingKeys.WorkflowGovernance,
                    isDefault ? null : new SGSFramework.Core.Abstractions.Governance.WorkflowGovernanceSettingValue(settings.ContractSeparationRequired, settings.CrDualSignoffRequired, settings.DfmApprovalRequired, settings.DfmUseWorkflow,
                        nextModules.Where(m => m.Value).ToDictionary(m => m.Key, m => m.Value)),
                    changes, clientIp, cancellationToken);

                _logger.LogInformation("專案 / 合約審批設定已更新並立即生效：{Changes}", string.Join("；", changes));
                await BroadcastAsync(SystemSettingCategories.WorkflowGovernance, cancellationToken);
            }

            var row = await FindAsync(SystemSettingKeys.WorkflowGovernance, tracking: false, cancellationToken);
            return new WorkflowGovernanceSettingsDto
            {
                ContractSeparationRequired = settings.ContractSeparationRequired,
                CrDualSignoffRequired = settings.CrDualSignoffRequired,
                DfmApprovalRequired = settings.DfmApprovalRequired,
                DfmUseWorkflow = settings.DfmUseWorkflow,
                RulUseWorkflow = settings.RulUseWorkflow,
                PmsContractUseWorkflow = settings.PmsContractUseWorkflow,
                PmsCrUseWorkflow = settings.PmsCrUseWorkflow,
                QtnUseWorkflow = settings.QtnUseWorkflow,
                ReqUseWorkflow = settings.ReqUseWorkflow,
                UpdatedAt = row?.UpdatedAt,
                UpdatedBy = row?.UpdatedByName,
                UnavailableFields = unavailable.ToList()
            };
        }

        public async Task<HealthSettingsDto> UpdateHealthAsync(HealthSettingsDto settings, string? clientIp, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(settings);

            var error = HealthSettingsValidator.Validate(settings);
            if (error is not null)
            {
                throw new ArgumentException(error);
            }

            var normalized = new HealthSettingsDto
            {
                ProbeTimeoutSeconds = settings.ProbeTimeoutSeconds,
                CacheSeconds = settings.CacheSeconds,
                RateLimitPerMinute = settings.RateLimitPerMinute,
                DisabledProbes = [.. settings.DisabledProbes.Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]
            };

            var previous = _healthRuntime.Current;
            var changes = new List<string>();

            void Compare<T>(string label, T oldValue, T newValue)
            {
                if (!EqualityComparer<T>.Default.Equals(oldValue, newValue))
                {
                    changes.Add($"{label}：{Format(oldValue)} → {Format(newValue)}");
                }
            }

            string Probes(IEnumerable<string> names) => string.Join('、', names.Order(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } s ? s : "（無）";

            Compare("探針逾時(秒)", previous.ProbeTimeoutSeconds, normalized.ProbeTimeoutSeconds);
            Compare("健康狀態快取(秒)", previous.CacheSeconds, normalized.CacheSeconds);
            Compare("每來源 IP 每分鐘請求上限", previous.RateLimitPerMinute, normalized.RateLimitPerMinute);
            Compare("停用探針", Probes(previous.DisabledProbes), Probes(normalized.DisabledProbes));

            // 與 appsettings 預設相同時不保留自訂設定，讓 appsettings 持續作為預設來源
            var defaults = _healthRuntime.Defaults;
            var isDefault = defaults.ProbeTimeoutSeconds == normalized.ProbeTimeoutSeconds
                && defaults.CacheSeconds == normalized.CacheSeconds
                && defaults.RateLimitPerMinute == normalized.RateLimitPerMinute
                && Probes(defaults.DisabledProbes) == Probes(normalized.DisabledProbes);
            var hasRow = await FindAsync(SystemSettingKeys.Health, tracking: false, cancellationToken) is not null;

            if (changes.Count == 0)
            {
                if (isDefault && hasRow)
                {
                    await SaveAsync<HealthSettingsDto>(SystemSettingKeys.Health, null, changes, clientIp, cancellationToken);
                }
            }
            else
            {
                if (isDefault) changes.Add("已恢復為 appsettings 預設值");

                await SaveAsync(SystemSettingKeys.Health, isDefault ? null : normalized, changes, clientIp, cancellationToken);

                // 寫入成功後才套用，避免資料庫與執行期設定不一致
                _healthRuntime.Apply(normalized);
                _logger.LogInformation("健康檢查參數已更新並立即生效：{Changes}", string.Join("；", changes));

                await BroadcastAsync(SystemSettingCategories.Health, cancellationToken);
            }

            var row = await FindAsync(SystemSettingKeys.Health, tracking: false, cancellationToken);
            var current = _healthRuntime.Current;
            current.UpdatedAt = row?.UpdatedAt;
            current.UpdatedBy = row?.UpdatedByName;
            return current;
        }

        public async Task<BrandingSettingsDto> GetBrandingAsync(CancellationToken cancellationToken = default)
        {
            if (_cache.TryGetValue(BrandingCacheKey, out BrandingSettingsDto? cached) && cached is not null)
            {
                return cached;
            }

            var row = await FindAsync(SystemSettingKeys.Branding, tracking: false, cancellationToken);
            var branding = Deserialize<BrandingSettingsDto>(row) ?? new BrandingSettingsDto();

            if (string.IsNullOrWhiteSpace(branding.SystemTitle))
            {
                branding.SystemTitle = DefaultSystemTitle;
            }

            if (string.IsNullOrWhiteSpace(branding.SystemSubtitle))
            {
                branding.SystemSubtitle = DefaultSystemSubtitle;
            }

            branding.UpdatedAt = row?.UpdatedAt;
            branding.UpdatedBy = row?.UpdatedByName;

            _cache.Set(BrandingCacheKey, branding, BrandingCacheDuration);
            return branding;
        }

        public async Task<BrandingSettingsDto> UpdateBrandingAsync(BrandingSettingsDto branding, string? clientIp, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(branding);

            var normalized = new BrandingSettingsDto
            {
                SystemTitle = branding.SystemTitle?.Trim() ?? string.Empty,
                SystemSubtitle = string.IsNullOrWhiteSpace(branding.SystemSubtitle) ? null : branding.SystemSubtitle.Trim(),
                LogoDataUrl = string.IsNullOrWhiteSpace(branding.LogoDataUrl) ? null : branding.LogoDataUrl.Trim()
            };

            if (normalized.SystemTitle.Length is 0 or > 100)
            {
                throw new ArgumentException("系統標題不可為空，且長度不可超過 100 字。");
            }

            if (normalized.SystemSubtitle is { Length: > 100 })
            {
                throw new ArgumentException("系統次標題長度不可超過 100 字。");
            }

            if (normalized.LogoDataUrl is not null)
            {
                ValidateLogo(normalized.LogoDataUrl);
            }

            var previous = await GetBrandingAsync(cancellationToken);

            var changes = new List<string>();
            if (!string.Equals(previous.SystemTitle, normalized.SystemTitle, StringComparison.Ordinal))
            {
                changes.Add($"系統標題：{previous.SystemTitle} → {normalized.SystemTitle}");
            }
            // previous 已套用預設值，故以「生效值」比較，清空次標題等同恢復預設
            var effectiveSubtitle = normalized.SystemSubtitle ?? DefaultSystemSubtitle;
            if (!string.Equals(previous.SystemSubtitle, effectiveSubtitle, StringComparison.Ordinal))
            {
                changes.Add($"系統次標題：{previous.SystemSubtitle} → {effectiveSubtitle}");
            }
            if (!string.Equals(previous.LogoDataUrl, normalized.LogoDataUrl, StringComparison.Ordinal))
            {
                changes.Add(normalized.LogoDataUrl is null ? "Logo：已移除（改用預設圖示）" : "Logo：已更新");
            }

            if (changes.Count == 0)
            {
                return previous;
            }

            await SaveAsync(SystemSettingKeys.Branding, normalized, changes, clientIp, cancellationToken);
            _cache.Remove(BrandingCacheKey);

            await BroadcastAsync(SystemSettingCategories.Branding, cancellationToken);
            return await GetBrandingAsync(cancellationToken);
        }

        public async Task<IdentityPolicySettingsDto> UpdateIdentityPolicyAsync(IdentityPolicySettingsDto policy, string? clientIp, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(policy);
            ArgumentNullException.ThrowIfNull(policy.Password);
            ArgumentNullException.ThrowIfNull(policy.Lockout);

            if (policy.Password.RequiredUniqueChars > policy.Password.RequiredLength)
            {
                throw new ArgumentException("相異字元數不可大於密碼最小長度。");
            }

            var normalized = new IdentityPolicySettingsDto
            {
                Password = policy.Password,
                Lockout = policy.Lockout
            };

            var previous = _identityPolicyRuntime.Current;
            var changes = DescribeChanges(previous, normalized);

            // 與 appsettings 預設規則相同時不保留自訂設定，讓 appsettings 持續作為預設來源 (日後調整 appsettings 即可生效)
            var isDefault = DescribeChanges(_identityPolicyRuntime.Defaults, normalized).Count == 0;
            if (changes.Count == 0)
            {
                if (isDefault)
                {
                    await SaveAsync<IdentityPolicySettingsDto>(SystemSettingKeys.IdentityPolicy, null, changes, clientIp, cancellationToken);
                }
                return previous;
            }

            if (isDefault)
            {
                changes.Add("已恢復為 appsettings 預設規則");
            }

            await SaveAsync(SystemSettingKeys.IdentityPolicy, isDefault ? null : normalized, changes, clientIp, cancellationToken);

            // 寫入成功後才套用，避免資料庫與執行期規則不一致
            _identityPolicyRuntime.Apply(normalized);
            _logger.LogInformation("Identity 規則已更新並立即生效：{Changes}", string.Join("；", changes));

            await BroadcastAsync(SystemSettingCategories.IdentityPolicy, cancellationToken);

            var current = _identityPolicyRuntime.Current;
            if (!isDefault)
            {
                current.UpdatedAt = _timeProvider.GetUtcNow();
                current.UpdatedBy = _currentUserService.UserName;
            }
            return current;
        }

        public async Task<IReadOnlyList<SystemSettingChangeLogDto>> GetChangeLogsAsync(int take, string? category = null, CancellationToken cancellationToken = default)
        {
            take = Math.Clamp(take, 1, 500);

            var normalized = await ResolveCategoryAsync(category, cancellationToken);

            var query = _dbContext.Set<SystemSettingChangeLog>().AsNoTracking();
            if (normalized is not null)
            {
                // 唯讀的外掛類別（來自 appsettings）沒有異動紀錄：回傳空清單
                if (!SystemSettingCategories.KeyByCategory.TryGetValue(normalized, out var settingKey)) return [];
                query = query.Where(l => l.SettingKey == settingKey);
            }

            return await query
                .OrderByDescending(l => l.CreatedAt)
                .Take(take)
                .Select(l => new SystemSettingChangeLogDto
                {
                    Id = l.Id,
                    SettingKey = l.SettingKey,
                    Summary = l.Summary,
                    ActorName = l.ActorName,
                    ClientIp = l.ClientIp,
                    CreatedAt = l.CreatedAt
                })
                .ToListAsync(cancellationToken);
        }

        public async Task<SystemSettingVersionsDto> GetVersionsAsync(CancellationToken cancellationToken = default)
        {
            // 版本以異動紀錄的最新時間戳為準：任何儲存（含恢復預設）都會寫入紀錄，故版本單調遞增。
            // 類別清單以類別目錄為準：外掛模組登錄後自動涵蓋；所屬模組不可用的類別整個不列出。
            var available = await _catalog.GetAvailableAsync(cancellationToken);

            var keys = SystemSettingCategories.KeyByCategory.Values.ToList();
            var latest = await _dbContext.Set<SystemSettingChangeLog>()
                .AsNoTracking()
                .Where(l => keys.Contains(l.SettingKey))
                .GroupBy(l => l.SettingKey)
                .Select(g => new { SettingKey = g.Key, UpdatedAt = g.Max(l => l.CreatedAt) })
                .ToListAsync(cancellationToken);

            var versions = new Dictionary<string, SystemSettingVersionItemDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in available)
            {
                var code = item.Contributor!.Code;
                // 沒有資料庫設定鍵的外掛唯讀類別：版本固定為 0（值隨 appsettings 變動，不經系統配置頁異動）
                var row = SystemSettingCategories.KeyByCategory.TryGetValue(code, out var settingKey)
                    ? latest.FirstOrDefault(x => string.Equals(x.SettingKey, settingKey, StringComparison.Ordinal))
                    : null;

                versions[code] = new SystemSettingVersionItemDto
                {
                    Version = row?.UpdatedAt.ToUnixTimeMilliseconds() ?? 0,
                    UpdatedAt = row?.UpdatedAt,
                    UnavailableFields = item.UnavailableFields
                };
            }

            return new SystemSettingVersionsDto { Versions = versions };
        }

        public async Task<SystemSettingCategoriesDto> GetCategoriesAsync(CancellationToken cancellationToken = default)
        {
            var available = await _catalog.GetAvailableAsync(cancellationToken);
            var versions = (await GetVersionsAsync(cancellationToken)).Versions;

            var categories = available.Select(item =>
            {
                var c = item.Contributor!;
                versions.TryGetValue(c.Code, out var version);
                return new SystemSettingCategoryInfoDto
                {
                    Code = c.Code,
                    Title = c.Title,
                    OwnerModule = c.OwnerModule,
                    ConfigSection = c.ConfigSection,
                    Source = c.Source switch
                    {
                        SystemSettingSource.Database => "database",
                        SystemSettingSource.AppSettingsAndDatabase => "appsettings+database",
                        _ => "appsettings"
                    },
                    Editable = c.Editable,
                    Endpoint = c.Endpoint,
                    Version = version?.Version ?? 0,
                    UpdatedAt = version?.UpdatedAt,
                    UnavailableFields = item.UnavailableFields,
                    Fields = c.Fields.Select(f => new SystemSettingFieldInfoDto
                    {
                        Name = f.Name,
                        OwnerModule = f.OwnerModule ?? c.OwnerModule,
                        Sensitive = f.Sensitive,
                        Available = !item.UnavailableFields.Contains(f.Name, StringComparer.Ordinal)
                    }).ToList()
                };
            }).ToList();

            return new SystemSettingCategoriesDto { Categories = categories };
        }

        private static void ValidateLogo(string dataUrl)
        {
            var match = LogoDataUrlRegex().Match(dataUrl);
            if (!match.Success)
            {
                throw new ArgumentException("Logo 格式不正確，僅支援 PNG、JPEG、GIF、WebP、SVG 圖檔。");
            }

            var base64 = match.Groups[2].Value;
            var padding = base64.EndsWith("==", StringComparison.Ordinal) ? 2 : base64.EndsWith('=') ? 1 : 0;
            var decodedBytes = (base64.Length / 4 * 3) - padding;

            if (decodedBytes > MaxLogoBytes)
            {
                throw new ArgumentException($"Logo 檔案大小不可超過 {MaxLogoBytes / 1024} KB。");
            }
        }

        private static List<string> DescribeChanges(IdentityPolicySettingsDto before, IdentityPolicySettingsDto after)
        {
            var changes = new List<string>();

            void Compare<T>(string label, T oldValue, T newValue)
            {
                if (!EqualityComparer<T>.Default.Equals(oldValue, newValue))
                {
                    changes.Add($"{label}：{Format(oldValue)} → {Format(newValue)}");
                }
            }

            Compare("密碼最小長度", before.Password.RequiredLength, after.Password.RequiredLength);
            Compare("相異字元數", before.Password.RequiredUniqueChars, after.Password.RequiredUniqueChars);
            Compare("需含數字", before.Password.RequireDigit, after.Password.RequireDigit);
            Compare("需含小寫字母", before.Password.RequireLowercase, after.Password.RequireLowercase);
            Compare("需含大寫字母", before.Password.RequireUppercase, after.Password.RequireUppercase);
            Compare("需含特殊符號", before.Password.RequireNonAlphanumeric, after.Password.RequireNonAlphanumeric);
            Compare("新帳號啟用鎖定", before.Lockout.AllowedForNewUsers, after.Lockout.AllowedForNewUsers);
            Compare("登入失敗次數上限", before.Lockout.MaxFailedAccessAttempts, after.Lockout.MaxFailedAccessAttempts);
            Compare("鎖定時間(分鐘)", before.Lockout.LockoutMinutes, after.Lockout.LockoutMinutes);

            return changes;
        }

        private static string Format<T>(T value) => value is bool b ? (b ? "是" : "否") : value?.ToString() ?? "—";

        /// <summary>
        /// 儲存設定並寫入異動紀錄；<paramref name="value"/> 為 null 時移除自訂設定 (回到 appsettings 預設)
        /// </summary>
        private async Task SaveAsync<T>(string key, T? value, IReadOnlyList<string> changes, string? clientIp, CancellationToken cancellationToken)
            where T : class
        {
            var now = _timeProvider.GetUtcNow();
            Guid? actorId = Guid.TryParse(_currentUserService.UserId, out var parsed) ? parsed : null;
            var actorName = _currentUserService.UserName;

            var row = await FindAsync(key, tracking: true, cancellationToken);
            if (value is null)
            {
                if (row is not null)
                {
                    _dbContext.Set<SystemSetting>().Remove(row);
                }
            }
            else
            {
                if (row is null)
                {
                    row = new SystemSetting { Key = key };
                    _dbContext.Set<SystemSetting>().Add(row);
                }

                row.Value = JsonSerializer.Serialize(value, SystemSettingKeys.JsonOptions);
                row.UpdatedAt = now;
                row.UpdatedByUserId = actorId;
                row.UpdatedByName = actorName;
            }

            if (changes.Count == 0)
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                return;
            }

            var summary = string.Join("；", changes);
            _dbContext.Set<SystemSettingChangeLog>().Add(new SystemSettingChangeLog
            {
                SettingKey = key,
                Summary = summary.Length > 2000 ? summary[..2000] : summary,
                ActorUserId = actorId,
                ActorName = actorName,
                ClientIp = clientIp,
                CreatedAt = now
            });

            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        private Task<SystemSetting?> FindAsync(string key, bool tracking, CancellationToken cancellationToken)
        {
            var query = _dbContext.Set<SystemSetting>().Where(s => s.Key == key);
            return (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(cancellationToken);
        }

        private static T? Deserialize<T>(SystemSetting? row) where T : class =>
            string.IsNullOrWhiteSpace(row?.Value) ? null : JsonSerializer.Deserialize<T>(row.Value, SystemSettingKeys.JsonOptions);

        private async Task BroadcastAsync(string category, CancellationToken cancellationToken)
        {
            try
            {
                await _permissionChangeNotifier.BroadcastAsync(SystemSettingKeys.ChangedReason, category, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 設定已儲存，推播失敗僅影響即時性（前端重新整理後即可取得）
                _logger.LogWarning(ex, "系統配置異動推播失敗。");
            }
        }
    }
}
