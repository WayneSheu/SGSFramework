using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.DFM.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 Infrastructure 層：DFMDbContext（schema dfm，含資料異動稽核）與 Migration 服務。</summary>
    public static IServiceCollection AddModuleDfmInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.AddModuleDatabaseWithAudit<DFMDbContext>(
                configuration,
                "PersistentSettings:ConnectionStrings",
                "dfm",
                dbContextOptionsBuilder =>
                {
                    var infrastructureAssembly = typeof(DFMDbContext).Assembly;
                    dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                    {
                        sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                        sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "dfm");
                    });
                });

            // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 Initializer 自行解析
            services.AddScoped<DfmMigrationService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[DFM.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
        }
    }
}
