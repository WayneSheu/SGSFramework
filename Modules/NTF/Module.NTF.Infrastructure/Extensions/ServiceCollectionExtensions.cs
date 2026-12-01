using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.NTF.Infrastructure.Dbcontexts;
using SGS.Modules.NTF.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.NTF.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 Infrastructure 層：NTFDbContext（schema ntf，含資料異動稽核）與 Migration 服務
    /// </summary>
    public static IServiceCollection AddModuleNtfInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.AddModuleDatabaseWithAudit<NTFDbContext>(
                configuration,
                "PersistentSettings:ConnectionStrings",
                "ntf",
                dbContextOptionsBuilder =>
                {
                    var infrastructureAssembly = typeof(NTFDbContext).Assembly;
                    dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                    {
                        sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                        sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "ntf");
                    });
                });

            // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 ModuleNtfInitializer 自行解析
            services.AddScoped<NtfMigrationService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[NTF.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
        }
    }
}
