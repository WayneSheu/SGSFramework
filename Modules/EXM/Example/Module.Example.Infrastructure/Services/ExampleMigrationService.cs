using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGSFramework.Core.Migrations;
using System.Reflection;

namespace SGS.Modules.Example.Infrastructure.Services
{
    /// <summary>
    /// Example 模組專屬的資料庫遷移服務，採手動 DDL 執行模式支援動態 ALC 環境。
    /// 建立 schema / 資料表屬 DDL，改用部署帳號 (MigrationConnection) 執行，結束即切回執行期帳號。
    /// </summary>
    public sealed class ExampleMigrationService : IMigrationService
    {
        private const string Schema = "example";

        private readonly ExampleDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ExampleMigrationService> _logger;

        public ExampleMigrationService(ExampleDbContext context, IConfiguration configuration, ILogger<ExampleMigrationService> logger)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        private static Dictionary<string, Type> LocalMigrationTypes() =>
            typeof(ExampleDbContext).Assembly.GetTypes()
                .Where(t => typeof(Migration).IsAssignableFrom(t)
                         && t.GetCustomAttributes(typeof(MigrationAttribute), false).Length > 0)
                .ToDictionary(t => t.GetCustomAttribute<MigrationAttribute>()!.Id, t => t);

        public IEnumerable<string> GetLocalMigrations() => LocalMigrationTypes().Keys.OrderBy(id => id).ToList();

        public async Task<IEnumerable<string>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using var _ = _context.Database.UseMigrationConnection(_configuration);
                await EnsureHistoryTableExistsAsync(cancellationToken).ConfigureAwait(false);
                return await _context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Example 模組] 取得已套用的 Migration 清單時發生錯誤。");
                return [];
            }
        }

        public async Task<IEnumerable<string>> GetPendingMigrationsAsync(CancellationToken cancellationToken = default)
        {
            var applied = await GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false);
            return GetLocalMigrations().Except(applied);
        }

        public async Task MigrateAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                _logger.LogInformation(">>> [Example 模組] 開始初始化模組資料庫結構與 Schema...");

                using var _ = _context.Database.UseMigrationConnection(_configuration);

                await _context.Database.ExecuteSqlRawAsync(
                    $"IF NOT EXISTS (SELECT * FROM sys.schemas WHERE name = '{Schema}') EXEC('CREATE SCHEMA {Schema}')",
                    cancellationToken).ConfigureAwait(false);

                await GrantRuntimeAccessAsync(cancellationToken).ConfigureAwait(false);
                await EnsureHistoryTableExistsAsync(cancellationToken).ConfigureAwait(false);

                var pending = (await GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
                if (pending.Count == 0)
                {
                    _logger.LogInformation(">>> [Example 模組] 資料庫結構已是最新的，無需重複套用。");
                    return;
                }

                var migrationTypes = LocalMigrationTypes();
                foreach (var migrationId in pending)
                {
                    if (migrationTypes.TryGetValue(migrationId, out var migrationType))
                    {
                        _logger.LogInformation(">>> [準備套用 Migration]: {MigrationId}", migrationId);
                        await ExecuteMigrationTypeAsync(migrationType, migrationId, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Example 模組] 資料庫遷移發生嚴重錯誤。");
                throw;
            }
        }

        /// <summary>
        /// 授予執行期帳號 schema 的 DML 權限（帳號取自 DefaultConnection 的 User Id；Windows 驗證時略過）。
        /// 部署帳號無權授權時僅記錄警告，請 DBA 手動授權。
        /// </summary>
        private async Task GrantRuntimeAccessAsync(CancellationToken cancellationToken)
        {
            var defaultConnection = _configuration["PersistentSettings:ConnectionStrings:DefaultConnection"];
            if (string.IsNullOrWhiteSpace(defaultConnection)) return;

            string? runtimeUser;
            try
            {
                runtimeUser = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(defaultConnection).UserID;
            }
            catch (ArgumentException)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(runtimeUser)) return;

            try
            {
                // 帳號名稱以參數傳入，並於 T-SQL 內以 QUOTENAME 組合，避免注入
                await _context.Database.ExecuteSqlRawAsync(
                    $$"""
                DECLARE @user sysname = {0};
                IF DATABASE_PRINCIPAL_ID(@user) IS NOT NULL
                BEGIN
                    DECLARE @sql nvarchar(400) = N'GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[{{Schema}}] TO ' + QUOTENAME(@user) + N';';
                    EXEC (@sql);
                END
                """,
                    [runtimeUser],
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Microsoft.Data.SqlClient.SqlException ex)
            {
                _logger.LogWarning(ex, "[Example 模組] 無法授予執行期帳號 {Schema} schema 權限，請由 DBA 手動授權。", Schema);
            }
        }

        private async Task EnsureHistoryTableExistsAsync(CancellationToken cancellationToken)
        {
            var sql = $@"
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[{Schema}].[__EFMigrationsHistory]') AND type in (N'U'))
BEGIN
    CREATE TABLE [{Schema}].[__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;";
            await _context.Database.ExecuteSqlRawAsync(sql, cancellationToken).ConfigureAwait(false);
        }

        public async Task DiagnosticMigrations()
        {
            var local = GetLocalMigrations().ToList();
            var applied = (await GetAppliedMigrationsAsync().ConfigureAwait(false)).ToList();
            var pending = local.Except(applied).ToList();

            _logger.LogInformation("[Example 模組 Migration 診斷] Local={Local}, Applied={Applied}, Pending={Pending}",
                local.Count, applied.Count, pending.Count);
            foreach (var m in pending)
            {
                _logger.LogWarning("   - [Pending] {MigrationId}", m);
            }
        }

        private async Task ExecuteMigrationTypeAsync(Type migrationType, string migrationId, CancellationToken cancellationToken)
        {
            var generator = _context.GetService<IMigrationsSqlGenerator>();
            var migration = (Migration)Activator.CreateInstance(migrationType)!;
            var builder = new MigrationBuilder(_context.Database.ProviderName);

            migrationType.GetMethod("Up", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?.Invoke(migration, [builder]);

            if (builder.Operations.Count == 0)
            {
                await _context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                return;
            }

            var commands = generator.Generate(builder.Operations, _context.Model);

            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (var command in commands)
                {
                    // ExecuteSqlRaw 以 string.Format 處理 SQL，大括號須跳脫
                    await _context.Database.ExecuteSqlRawAsync(command.CommandText.Replace("{", "{{").Replace("}", "}}"), cancellationToken).ConfigureAwait(false);
                }

                var productVersion = typeof(DbContext).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "10.0.0";
                await _context.Database.ExecuteSqlRawAsync(
                    $"INSERT INTO [{Schema}].[__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES ({{0}}, {{1}})",
                    [migrationId, productVersion],
                    cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation(">>> [Example 模組] Migration {MigrationId} 套用成功。", migrationId);
            }
            catch (Exception)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }
    }
}
