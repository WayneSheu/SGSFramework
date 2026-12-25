using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.SystemSettings;
using SGSFramework.Identity.Abstractions;

namespace SGSFramework.Identity.Services
{
    /// <summary>
    /// <see cref="ISystemSettingCategoryCatalog"/> 實作。DI 註冊不會隨模組卸載移除，
    /// 因此每次查詢都以模組管理的「啟用中模組」即時判斷，確保卸載 / 停用 / 未安裝的模組配置不會顯示。
    /// </summary>
    public sealed class SystemSettingCategoryCatalog : ISystemSettingCategoryCatalog
    {
        private readonly Dictionary<string, ISystemSettingCategoryContributor> _byCode;
        private readonly IModuleStatusReader _moduleStatus;

        public SystemSettingCategoryCatalog(
            IEnumerable<ISystemSettingCategoryContributor> contributors,
            IModuleStatusReader moduleStatusReader)
        {
            ArgumentNullException.ThrowIfNull(contributors);
            _moduleStatus = moduleStatusReader ?? throw new ArgumentNullException(nameof(moduleStatusReader));

            _byCode = new Dictionary<string, ISystemSettingCategoryContributor>(StringComparer.OrdinalIgnoreCase);
            foreach (var contributor in contributors)
            {
                // 同代碼重複登錄屬程式錯誤：啟動即失敗，避免兩個模組互相覆蓋對方的配置
                if (!_byCode.TryAdd(contributor.Code, contributor))
                {
                    throw new InvalidOperationException($"系統配置類別代碼重複登錄：{contributor.Code}。");
                }
            }

            RegisteredCodes = _byCode.Keys.OrderBy(c => c, StringComparer.Ordinal).ToList();
        }

        public IReadOnlyList<string> RegisteredCodes { get; }

        public async Task<SystemSettingCategoryAvailability> GetAvailabilityAsync(string code, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(code) || !_byCode.TryGetValue(code.Trim(), out var contributor))
            {
                return new SystemSettingCategoryAvailability(null, false, []);
            }

            var active = await _moduleStatus.GetActiveModuleNamesAsync(cancellationToken);
            return Evaluate(contributor, active);
        }

        public async Task<IReadOnlyList<SystemSettingCategoryAvailability>> GetAvailableAsync(CancellationToken cancellationToken = default)
        {
            var active = await _moduleStatus.GetActiveModuleNamesAsync(cancellationToken);
            return _byCode.Values
                .Select(c => Evaluate(c, active))
                .Where(a => a.Available)
                .OrderBy(a => a.Contributor!.Code, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// 欄位有效擁有者 = 欄位自訂擁有者 ?? 類別擁有者；擁有者為 null（核心）永遠可用。
        /// 類別可用條件：沒有欄位宣告時看類別擁有者；有欄位宣告時至少一個欄位可用。
        /// </summary>
        internal static SystemSettingCategoryAvailability Evaluate(ISystemSettingCategoryContributor contributor, IReadOnlySet<string> activeModules)
        {
            bool IsActive(string? owner) => owner is null || activeModules.Contains(owner);

            if (contributor.Fields.Count == 0)
            {
                return new SystemSettingCategoryAvailability(contributor, IsActive(contributor.OwnerModule), []);
            }

            var unavailable = contributor.Fields
                .Where(f => !IsActive(f.OwnerModule ?? contributor.OwnerModule))
                .Select(f => f.Name)
                .ToList();

            return new SystemSettingCategoryAvailability(contributor, unavailable.Count < contributor.Fields.Count, unavailable);
        }
    }
}
