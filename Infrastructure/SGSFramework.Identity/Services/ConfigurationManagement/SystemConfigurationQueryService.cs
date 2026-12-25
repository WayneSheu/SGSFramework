using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.Entities.SystemConfigurations;
using SGSFramework.Core.Configurations.Management;
using SGSFramework.Core.Paginations;

namespace SGSFramework.Identity.Services.ConfigurationManagement
{
    /// <summary>
    /// 設定項目投影：遮蔽型的 ParamValue 在資料庫端就被排除，密文與明文都不會進入應用程式記憶體或回應。
    /// </summary>
    public static class ConfigItemProjection
    {
        public static IQueryable<ConfigItemDto> Project(IQueryable<SystemConfiguration> source) =>
            source.Select(x => new ConfigItemDto
            {
                Id = x.Id,
                ScopeType = x.ScopeType,
                ModuleCode = x.ModuleCode,
                Category = x.Category,
                SetupGuide = x.SetupGuide,
                EffectiveStage = x.EffectiveStage,
                ParamName = x.ParamName,
                Description = x.Description,
                DefaultValue = x.IsMasked ? null : x.DefaultValue,
                Value = x.IsMasked ? null : x.ParamValue,
                HasValue = x.ParamValue != null && x.ParamValue != "",
                IsMasked = x.IsMasked,
                IsRequired = x.IsRequired,
                IsReadOnly = x.IsReadOnly,
                Version = x.Version,
                UpdatedAt = x.UpdatedAt,
                UpdatedBy = x.UpdatedBy
            });

        /// <summary>補上無法在 SQL 端表達的衍生欄位</summary>
        public static ConfigItemDto Finish(ConfigItemDto dto)
        {
            dto.MaskedValue = dto.IsMasked && dto.HasValue ? ConfigItemDto.MaskSymbol : null;
            dto.IsEditable = !dto.IsReadOnly && dto.EffectiveStage != ConfigEffectiveStage.Deploy;
            dto.RequiresReload = dto.EffectiveStage == ConfigEffectiveStage.Startup;
            return dto;
        }
    }

    public sealed class SystemConfigurationQueryService(DbContext dbContext) : ISystemConfigurationQueryService
    {
        public async Task<PagedResult<ConfigItemDto>> SearchAsync(ConfigSearchRequest request, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var pageIndex = Math.Max(1, request.PageIndex);
            var pageSize = Math.Clamp(request.PageSize, 1, ConfigSearchRequest.MaxPageSize);

            var query = dbContext.Set<SystemConfiguration>().AsNoTracking();

            if (request.ScopeType is { } scope) query = query.Where(x => x.ScopeType == scope);
            if (!string.IsNullOrWhiteSpace(request.ModuleCode))
            {
                var module = request.ModuleCode.Trim();
                query = query.Where(x => x.ModuleCode == module);
            }

            if (!string.IsNullOrWhiteSpace(request.Category))
            {
                var category = request.Category.Trim();
                query = query.Where(x => x.Category == category);
            }

            if (!string.IsNullOrWhiteSpace(request.Keyword))
            {
                var keyword = request.Keyword.Trim();
                query = query.Where(x => x.ParamName.Contains(keyword) || x.Description.Contains(keyword));
            }

            var total = await query.CountAsync(ct).ConfigureAwait(false);
            var items = await ConfigItemProjection.Project(
                    query.OrderBy(x => x.ScopeType).ThenBy(x => x.ModuleCode).ThenBy(x => x.Category).ThenBy(x => x.ParamName)
                        .Skip((pageIndex - 1) * pageSize).Take(pageSize))
                .ToListAsync(ct).ConfigureAwait(false);

            foreach (var item in items) ConfigItemProjection.Finish(item);
            return new PagedResult<ConfigItemDto>(items, total, pageIndex, pageSize);
        }

        public async Task<ConfigItemDto?> GetAsync(Guid id, CancellationToken ct = default)
        {
            var dto = await ConfigItemProjection.Project(dbContext.Set<SystemConfiguration>().AsNoTracking().Where(x => x.Id == id))
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            return dto is null ? null : ConfigItemProjection.Finish(dto);
        }

        public async Task<IReadOnlyList<string>> GetModuleCodesAsync(CancellationToken ct = default) =>
            await dbContext.Set<SystemConfiguration>().AsNoTracking()
                .Where(x => x.ModuleCode != "")
                .Select(x => x.ModuleCode).Distinct().OrderBy(x => x)
                .ToListAsync(ct).ConfigureAwait(false);
    }
}
