using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.AGW.Infrastructure.Dbcontexts;
using SGS.Modules.AGW.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.AGW.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 Infrastructure 層：AGWDbContext（schema agw，含資料異動稽核）與 Migration 服務
    /// </summary>
    public static IServiceCollection AddModuleAgwInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.AddModuleDatabaseWithAudit<AGWDbContext>(
                configuration,
                "PersistentSettings:ConnectionStrings",
                "agw",
                dbContextOptionsBuilder =>
                {
                    var infrastructureAssembly = typeof(AGWDbContext).Assembly;
                    dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                    {
                        sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                        sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "agw");
                    });
                });

            // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 ModuleAgwInitializer 自行解析
            services.AddScoped<AgwMigrationService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[AGW.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
        }
    }
}
