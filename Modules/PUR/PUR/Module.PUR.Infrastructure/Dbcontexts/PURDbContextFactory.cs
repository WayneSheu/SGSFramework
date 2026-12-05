using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SGSFramework.AuditLog.Abstractions;
using SGSFramework.AuditLog.Channels;
using SGSFramework.AuditLog.Interceptors;

namespace SGS.Modules.PUR.Infrastructure.Dbcontexts
{
    /// <summary>設計時期 DbContext 工廠，供 dotnet ef migrations add 使用。</summary>
    public class PURDbContextFactory : IDesignTimeDbContextFactory<PURDbContext>
    {
        public PURDbContext CreateDbContext(string[] args)
        {
            var assemblyLocation = typeof(PURDbContext).Assembly.Location;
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

            var optionsBuilder = new DbContextOptionsBuilder<PURDbContext>();
            optionsBuilder.UseSqlServer(connectionString, sql =>
            {
                sql.MigrationsAssembly(typeof(PURDbContext).Assembly.FullName
                    ?? throw new InvalidOperationException("無法取得 DbContext Assembly 的完整名稱。"));
                sql.MigrationsHistoryTable("__EFMigrationsHistory", "pur");
            });

            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddConsole());
            services.AddHttpContextAccessor();
            services.AddSingleton<IAuditChannel<PURDbContext>, AuditChannel<PURDbContext>>();
            services.AddTransient<AuditInterceptor>();

            using var serviceProvider = services.BuildServiceProvider();
            optionsBuilder.AddInterceptors(serviceProvider.GetRequiredService<AuditInterceptor>());

            return new PURDbContext(optionsBuilder.Options);
        }
    }
}
