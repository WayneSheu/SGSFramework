using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Entities.SystemConfigurations;
using SGSFramework.Core.Configurations.Management;

namespace SGSFramework.Identity.Services.ConfigurationManagement
{
    /// <summary>
    /// 外掛預設參數同步（冪等）：新增缺少的列；既有列保留 ParamValue 與 Version，僅同步定義欄位。
    /// 例外：IsMasked 或 DefaultValue 改變時需同步調整儲存形式並遞增 Version，否則其他節點的快取不會失效。
    /// </summary>
    public sealed class PluginConfigurationSeeder(
        DbContext dbContext,
        IConfigurationProtector protector,
        TimeProvider timeProvider,
        ILogger<PluginConfigurationSeeder> logger) : IPluginConfigurationSeeder
    {
        public async Task SeedAsync(string moduleCode, IReadOnlyCollection<PluginConfigDefinition> definitions, CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(moduleCode);
            ArgumentNullException.ThrowIfNull(definitions);

            moduleCode = moduleCode.Trim();
            var duplicated = definitions.GroupBy(d => d.ParamName, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            if (duplicated is not null)
            {
                throw new ArgumentException($"模組 {moduleCode} 的預設參數名稱重複：{duplicated.Key}。", nameof(definitions));
            }

            foreach (var d in definitions)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(d.ParamName);
                ArgumentException.ThrowIfNullOrWhiteSpace(d.Category);
            }

            try
            {
                await ApplyAsync(moduleCode, definitions, ct).ConfigureAwait(false);
            }
            catch (DbUpdateException ex)
            {
                // 多節點同時啟動可能同時新增同一列（唯一索引衝突）：重新載入後再同步一次，列已存在即僅更新定義
                logger.LogWarning(ex, "外掛 {ModuleCode} 預設參數同步發生衝突，重新載入後重試一次。", moduleCode);
                dbContext.ChangeTracker.Clear();
                await ApplyAsync(moduleCode, definitions, ct).ConfigureAwait(false);
            }
        }

        private async Task ApplyAsync(string moduleCode, IReadOnlyCollection<PluginConfigDefinition> definitions, CancellationToken ct)
        {
            var set = dbContext.Set<SystemConfiguration>();
            var existing = await set
                .Where(x => x.ScopeType == ConfigScopeType.Plugin && x.ModuleCode == moduleCode)
                .ToDictionaryAsync(x => x.ParamName, StringComparer.Ordinal, ct)
                .ConfigureAwait(false);

            var now = timeProvider.GetUtcNow();
            int added = 0, updated = 0;

            foreach (var def in definitions)
            {
                if (!existing.TryGetValue(def.ParamName, out var row))
                {
                    set.Add(new SystemConfiguration
                    {
                        ScopeType = ConfigScopeType.Plugin,
                        ModuleCode = moduleCode,
                        ParamName = def.ParamName,
                        Category = def.Category,
                        Description = def.Description,
                        SetupGuide = def.SetupGuide,
                        EffectiveStage = def.EffectiveStage,
                        DefaultValue = def.IsMasked ? null : def.DefaultValue,
                        ParamValue = string.IsNullOrEmpty(def.DefaultValue) ? null : (def.IsMasked ? protector.Protect(def.DefaultValue) : def.DefaultValue),
                        IsMasked = def.IsMasked,
                        IsRequired = def.IsRequired,
                        IsReadOnly = def.IsReadOnly,
                        Version = 1,
                        UpdatedAt = now,
                        UpdatedBy = "system-seeder"
                    });
                    added++;
                    continue;
                }

                var changed = false;
                var storedChanged = false;

                changed |= !string.Equals(row.Category, def.Category, StringComparison.Ordinal) && Apply(() => row.Category = def.Category);
                changed |= !string.Equals(row.Description, def.Description, StringComparison.Ordinal) && Apply(() => row.Description = def.Description);
                changed |= Set(row.SetupGuide, def.SetupGuide, v => row.SetupGuide = v);
                changed |= row.EffectiveStage != def.EffectiveStage && Apply(() => row.EffectiveStage = def.EffectiveStage);
                changed |= row.IsRequired != def.IsRequired && Apply(() => row.IsRequired = def.IsRequired);
                changed |= row.IsReadOnly != def.IsReadOnly && Apply(() => row.IsReadOnly = def.IsReadOnly);

                // 遮蔽型的預設值不落地於 DefaultValue（避免機密明文留在資料表）
                var newDefault = def.IsMasked ? null : def.DefaultValue;
                storedChanged |= Set(row.DefaultValue, newDefault, v => row.DefaultValue = v);

                if (row.IsMasked != def.IsMasked)
                {
                    // 遮蔽旗標改變：既有值轉換儲存形式（明文 ↔ 密文），內容不變
                    if (!string.IsNullOrEmpty(row.ParamValue))
                    {
                        row.ParamValue = def.IsMasked ? protector.Protect(row.ParamValue) : protector.Unprotect(row.ParamValue);
                    }

                    row.IsMasked = def.IsMasked;
                    storedChanged = true;
                }

                if (storedChanged)
                {
                    row.Version++;
                }

                if (changed || storedChanged)
                {
                    row.UpdatedAt = now;
                    row.UpdatedBy = "system-seeder";
                    updated++;
                }
            }

            if (added + updated > 0)
            {
                await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            logger.LogInformation("外掛 {ModuleCode} 預設參數同步完成：新增 {Added} 筆、更新定義 {Updated} 筆。", moduleCode, added, updated);
        }

        private static bool Set(string? current, string? incoming, Action<string?> assign)
        {
            if (string.Equals(current, incoming, StringComparison.Ordinal)) return false;
            assign(incoming);
            return true;
        }

        private static bool Apply(Action action)
        {
            action();
            return true;
        }
    }
}
