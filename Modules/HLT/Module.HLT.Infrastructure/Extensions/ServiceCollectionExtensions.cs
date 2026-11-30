using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.HLT.Infrastructure.Dbcontexts;
using SGS.Modules.HLT.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.HLT.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 Infrastructure 層：HLTDbContext（schema hlt，含資料異動稽核）與 Migration 服務
    /// </summary>
    public static IServiceCollection AddModuleHltInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.AddModuleDatabaseWithAudit<HLTDbContext>(
                configuration,
                "PersistentSettings:ConnectionStrings",
                "hlt",
                dbContextOptionsBuilder =>
                {
                    var infrastructureAssembly = typeof(HLTDbContext).Assembly;
                    dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                    {
                        sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                        sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "hlt");
                    });
                });

            // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 ModuleHltInitializer 自行解析
            services.AddScoped<HltMigrationService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[HLT.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
        }
    }
}
