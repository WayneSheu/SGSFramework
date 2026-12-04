using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SGSFramework.AuditLog.Abstractions;
using SGSFramework.AuditLog.Channels;
using SGSFramework.AuditLog.Interceptors;

namespace SGS.Modules.XXX1.Infrastructure.Dbcontexts
{
    /// <summary>設計時期 DbContext 工廠，供 dotnet ef migrations add 使用。</summary>
    public class XXX1DbContextFactory : IDesignTimeDbContextFactory<XXX1DbContext>
    {
        public XXX1DbContext CreateDbContext(string[] args)
        {
            var assemblyLocation = typeof(XXX1DbContext).Assembly.Location;
            var assemblyDirectory = string.IsNullOrWhiteSpace(assemblyLocation)
                ? AppContext.BaseDirectory
                : Path.GetDirectoryName(assemblyLocation) ?? AppContext.BaseDirectory;

            var configuration = new ConfigurationBuilder()
                .SetBasePath(assemblyDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .AddJsonFile("appsettings.Development.json", optional: true)
                .AddJsonFile("claudesettings.json", optional: true) // 受保護機密組態 (不入版控)
                .AddEnvironmentVariables()
                .Build();

            var connectionStrings = configuration.GetSection("PersistentSettings:ConnectionStrings");
            var connectionString = new[] { connectionStrings["MigrationConnection"], connectionStrings["DefaultConnection"] }
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                ?? "Server=localhost;Database=PhysLIMS_DB;Integrated Security=True;TrustServerCertificate=True;";

            var optionsBuilder = new DbContextOptionsBuilder<XXX1DbContext>();
            optionsBuilder.UseSqlServer(connectionString, sql =>
            {
                sql.MigrationsAssembly(typeof(XXX1DbContext).Assembly.FullName
                    ?? throw new InvalidOperationException("無法取得 DbContext Assembly 的完整名稱。"));
                sql.MigrationsHistoryTable("__EFMigrationsHistory", "xxx1");
            });

            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddConsole());
            services.AddHttpContextAccessor();
            services.AddSingleton<IAuditChannel<XXX1DbContext>, AuditChannel<XXX1DbContext>>();
            services.AddTransient<AuditInterceptor>();

            using var serviceProvider = services.BuildServiceProvider();
            optionsBuilder.AddInterceptors(serviceProvider.GetRequiredService<AuditInterceptor>());

            return new XXX1DbContext(optionsBuilder.Options);
        }
    }
}
