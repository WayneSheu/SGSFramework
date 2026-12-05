using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGS.Modules.Example.Infrastructure.Services;
using SGSFramework.AuditLog.Extensions;

namespace SGS.Modules.Example.Infrastructure.Extensions
{
    public static class ServiceCollectionExtensions
    {
        /// <summary>註冊 Infrastructure 層：ExampleDbContext（schema example，含資料異動稽核）與 Migration 服務。</summary>
        public static IServiceCollection AddModuleExampleInfrastructure(this IServiceCollection services, IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);

            try
            {
                services.AddModuleDatabaseWithAudit<ExampleDbContext>(
                    configuration,
                    "PersistentSettings:ConnectionStrings",
                    "example",
                    dbContextOptionsBuilder =>
                    {
                        var infrastructureAssembly = typeof(ExampleDbContext).Assembly;
                        dbContextOptionsBuilder.UseSqlServer(sqlOptions =>
                        {
                            sqlOptions.MigrationsAssembly(infrastructureAssembly.FullName);
                            sqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", "example");
                        });
                    });

                // 以具體型別註冊（不註冊 IMigrationService，避免覆蓋其他模組）；由 Initializer 自行解析
                services.AddScoped<ExampleMigrationService>();
                return services;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("[Example.Infrastructure] 資料庫與持久化服務註冊失敗", ex);
            }
        }
    }
}
