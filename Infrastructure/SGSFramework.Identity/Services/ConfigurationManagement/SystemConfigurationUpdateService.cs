using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.SystemConfigurations;
using SGSFramework.Core.Abstractions.Entities.SystemSettings;
using SGSFramework.Core.Configurations.Management;
using SGSFramework.Core.Abstractions.Identities;
using System.Globalization;

namespace SGSFramework.Identity.Services.ConfigurationManagement
{
    /// <summary>
    /// 參數更新服務：檢查唯讀 / 必填 / ExpectedVersion；遮蔽值未變保留原密文、變更則加密；
    /// 遞增 Version；資料庫提交成功後才失效快取並推播，失效或推播失敗不回滾已寫入的設定。
    /// </summary>
    public sealed class SystemConfigurationUpdateService(
        DbContext dbContext,
        IConfigurationProtector protector,
        IConfigurationCacheInvalidator cacheInvalidator,
        ICurrentUserService currentUser,
        IPermissionChangeNotifier notifier,
        TimeProvider timeProvider,
        ILogger<SystemConfigurationUpdateService> logger) : ISystemConfigurationUpdateService
    {
        private const int MaxSummaryValueLength = 100;

        public async Task<ConfigItemDto> UpdateAsync(Guid id, ConfigUpdateRequest request, string? clientIp, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var set = dbContext.Set<SystemConfiguration>();
            var row = await set.FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false)
                ?? throw new ConfigurationNotFoundException("找不到指定的配置參數。");

            if (row.IsReadOnly || row.EffectiveStage == ConfigEffectiveStage.Deploy)
            {
                throw new ConfigurationReadOnlyException("此參數為唯讀或部署階段參數，不可由系統修改。");
            }

            if (request.ExpectedVersion != row.Version)
            {
                throw new ConfigurationConflictException("此參數已被其他人更新，請重新載入後再修改。", row.Version);
            }

            var incoming = string.IsNullOrWhiteSpace(request.Value) ? null : request.Value;
            var hasExisting = !string.IsNullOrEmpty(row.ParamValue);

            // 遮蔽值未變更：前端回傳遮罩符號，保留原密文
            var keepMasked = row.IsMasked && incoming is not null && string.Equals(incoming, ConfigItemDto.MaskSymbol, StringComparison.Ordinal);
            if (keepMasked && !hasExisting)
            {
                incoming = null;
                keepMasked = false;
            }

            if (row.IsRequired && !keepMasked && incoming is null)
            {
                throw new ArgumentException($"參數 {row.ParamName} 為必填，不可為空。");
            }

            if (incoming is { Length: > SystemConfigurationEntityConfiguration.MaxValueLength })
            {
                throw new ArgumentException($"參數值長度不可超過 {SystemConfigurationEntityConfiguration.MaxValueLength} 字元。");
            }

            var unchanged = keepMasked || IsSameValue(row, incoming);
            if (unchanged)
            {
                return await LoadDtoAsync(id, ct).ConfigureAwait(false);
            }

            var oldDisplay = row.IsMasked ? null : row.ParamValue;
            row.ParamValue = incoming is null ? null : (row.IsMasked ? protector.Protect(incoming) : incoming);
            row.Version++;
            row.UpdatedAt = timeProvider.GetUtcNow();
            row.UpdatedBy = currentUser.UserName;

            Guid? actorId = Guid.TryParse(currentUser.UserId, out var parsed) ? parsed : null;
            var summary = row.IsMasked
                ? string.Create(CultureInfo.InvariantCulture, $"{row.ParamName}：已更新（值已遮蔽）")
                : string.Create(CultureInfo.InvariantCulture, $"{row.ParamName}：{Shorten(oldDisplay)} → {Shorten(incoming)}");

            var owner = row.ScopeType == ConfigScopeType.System ? "System" : row.ModuleCode;
            var settingKey = string.Create(CultureInfo.InvariantCulture, $"Config:{owner}:{row.ParamName}");
            dbContext.Set<SystemSettingChangeLog>().Add(new SystemSettingChangeLog
            {
                SettingKey = settingKey.Length > 100 ? settingKey[..100] : settingKey,
                Summary = summary,
                ActorUserId = actorId,
                ActorName = currentUser.UserName,
                ClientIp = clientIp,
                CreatedAt = row.UpdatedAt
            });

            try
            {
                await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                dbContext.ChangeTracker.Clear();
                var current = await set.AsNoTracking().Where(x => x.Id == id).Select(x => (long?)x.Version).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                throw new ConfigurationConflictException("此參數已被其他人更新，請重新載入後再修改。", current ?? 0);
            }

            // 交易已提交：以下失敗皆不影響已寫入的設定
            await AfterCommitAsync(row, ct).ConfigureAwait(false);

            return await LoadDtoAsync(id, ct).ConfigureAwait(false);
        }

        private bool IsSameValue(SystemConfiguration row, string? incoming)
        {
            var current = string.IsNullOrEmpty(row.ParamValue) ? null : (row.IsMasked ? protector.Unprotect(row.ParamValue) : row.ParamValue);
            return string.Equals(current, incoming, StringComparison.Ordinal);
        }

        private async Task AfterCommitAsync(SystemConfiguration row, CancellationToken ct)
        {
            try
            {
                await cacheInvalidator.InvalidateAsync(row.ScopeType, row.ModuleCode, row.ParamName, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "配置快取失效失敗（設定已儲存，其他節點將於輪詢或 TTL 到期後更新）：{ModuleCode}/{ParamName}。", row.ModuleCode, row.ParamName);
            }

            try
            {
                await notifier.BroadcastAsync(ConfigurationManagementKeys.ChangedReason, ConfigurationManagementKeys.Category, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "配置異動推播失敗（設定已儲存）。");
            }
        }

        private async Task<ConfigItemDto> LoadDtoAsync(Guid id, CancellationToken ct)
        {
            var dto = await ConfigItemProjection.Project(dbContext.Set<SystemConfiguration>().AsNoTracking().Where(x => x.Id == id))
                .FirstAsync(ct).ConfigureAwait(false);
            return ConfigItemProjection.Finish(dto);
        }

        private static string Shorten(string? value) =>
            string.IsNullOrEmpty(value) ? "（空）" : value.Length > MaxSummaryValueLength ? value[..MaxSummaryValueLength] + "…" : value;
    }
}
