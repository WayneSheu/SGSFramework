using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.PUR.Infrastructure.Dbcontexts;
using SGS.Modules.PUR.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.PUR.Infrastructure.Extensions
{
    public static class ServiceCollectionExtensions
    {
        /// <summary>註冊 Infrastructure 層：PURDbContext（schema pur，含資料異動稽核）與 Migration 服務。</summary>
        public static IServiceCollection AddModulePurInfrastructure(this IServiceCollection services, IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);

            try
            {
                services.AddModuleDatabaseWithAudit<PURDbContext>(
                    configuration,
                    "PersistentSettings:ConnectionStrings",
                    "pur",
                    dbContextOptionsBuilder =>
                    {
                        var infrastructureAssembly = typeof(PURDbContext).Assembly;
                        dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                        {
                            sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                            sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "pur");
                        });
                    });

                // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 Initializer 自行解析
                services.AddScoped<PurMigrationService>();
                return services;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("[PUR.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
            }
        }
    }
}
