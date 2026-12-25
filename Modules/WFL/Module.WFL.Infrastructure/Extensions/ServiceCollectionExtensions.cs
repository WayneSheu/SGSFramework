using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.WFL.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 Infrastructure 層：WFLDbContext（schema wf，含資料異動稽核）與 Migration 服務。</summary>
    public static IServiceCollection AddModuleWflInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.AddModuleDatabaseWithAudit<WFLDbContext>(
                configuration,
                "PersistentSettings:ConnectionStrings",
                "wf",
                dbContextOptionsBuilder =>
                {
                    var infrastructureAssembly = typeof(WFLDbContext).Assembly;
                    dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                    {
                        sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                        sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "wf");
                    });
                });

            // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 Initializer 自行解析
            services.AddScoped<WflMigrationService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[WFL.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
        }
    }
}
