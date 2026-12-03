using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.MODCODE.Infrastructure.Dbcontexts;
using SGS.Modules.MODCODE.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.MODCODE.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 Infrastructure 層：MODCODEDbContext（schema modlower，含資料異動稽核）與 Migration 服務。</summary>
    public static IServiceCollection AddModuleModPascalInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            services.AddModuleDatabaseWithAudit<MODCODEDbContext>(
                configuration,
                "PersistentSettings:ConnectionStrings",
                "modlower",
                dbContextOptionsBuilder =>
                {
                    var infrastructureAssembly = typeof(MODCODEDbContext).Assembly;
                    dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                    {
                        sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                        sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "modlower");
                    });
                });

            // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 Initializer 自行解析
            services.AddScoped<ModPascalMigrationService>();
            return services;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("[MODCODE.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
        }
    }
}
