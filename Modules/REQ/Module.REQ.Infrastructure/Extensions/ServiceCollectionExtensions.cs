using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.REQ.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 Infrastructure 層：REQDbContext（schema req，含資料異動稽核）與 Migration 服務
    /// </summary>
    public static IServiceCollection AddModuleReqInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.AddModuleDatabaseWithAudit<REQDbContext>(
                configuration,
                "PersistentSettings:ConnectionStrings",
                "req",
                dbContextOptionsBuilder =>
                {
                    var infrastructureAssembly = typeof(REQDbContext).Assembly;
                    dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                    {
                        sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                        sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "req");
                    });
                });

            // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 ModuleReqInitializer 自行解析
            services.AddScoped<ReqMigrationService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[REQ.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
        }
    }
}
