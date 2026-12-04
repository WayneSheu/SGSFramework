using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.XXX1.Infrastructure.Dbcontexts;
using SGS.Modules.XXX1.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.XXX1.Infrastructure.Extensions
{
    public static class ServiceCollectionExtensions
    {
        /// <summary>註冊 Infrastructure 層：XXX1DbContext（schema xxx1，含資料異動稽核）與 Migration 服務。</summary>
        public static IServiceCollection AddModuleXxx1Infrastructure(this IServiceCollection services, IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);

            try
            {
                services.AddModuleDatabaseWithAudit<XXX1DbContext>(
                    configuration,
                    "PersistentSettings:ConnectionStrings",
                    "xxx1",
                    dbContextOptionsBuilder =>
                    {
                        var infrastructureAssembly = typeof(XXX1DbContext).Assembly;
                        dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                        {
                            sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                            sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "xxx1");
                        });
                    });

                // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 Initializer 自行解析
                services.AddScoped<Xxx1MigrationService>();
                return services;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("[XXX1.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
            }
        }
    }
}
