using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Entities.Ledgers;
using SGSFramework.Core.Abstractions.Entities.Modules;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Core.Abstractions.Permissions.Entities;
using SGSFramework.Core.Abstractions.Permissions.Identities;
using SGSFramework.Core.Identiies.Tenants;
using SGSFramework.Core.Migrations;
using SGSFramework.Core.Security.FieldEncryption;
using SGSFramework.Infrastructure.Persistence.Configurations;
using SGSFramework.Persistent.Abstractions.Dbcontexts;
using SGSFramework.Persistent.Extensions;

namespace PhysLIMS.API.Dbcontexts;

public class PhysLIMSDbContext : BaseIdentityDbContext<ApplicationUser, ApplicationRole, Guid, PhysLIMSDbContext>, ICoreDbContext, ITokenDbContext
{
    public PhysLIMSDbContext(DbContextOptions<PhysLIMSDbContext> options, ITenantService? tenantService = null)
        : base(options, tenantService)
    {
    }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;
    public new DbSet<UserRefreshToken> UserRefreshTokens { get; set; } = null!;
    public new DbSet<RemediationTicket> RemediationTickets { get; set; } = null!;
    public DbSet<ModuleMetadata> ModuleMetadatas { get; set; } = null!;
    public DbSet<ControllerMetadata> ControllerMetadata { get; set; } = null!;
    public new DbSet<MenuItem> MenuItems { get; set; } = null!;
    public DbSet<PermissionGrant> PermissionGrants { get; set; } = null!;
    public DbSet<UserResourceGrant> UserResourceGrants { get; set; } = null!;
    public DbSet<PermissionMetadata> Permissions { get; set; } = null!;

    public DbSet<UserLabMapping> UserLabMappings { get; set; } = null!;
    public DbSet<UserLabPermission> UserLabPermissions { get; set; } = null!;
    public DbSet<UserGlobalPermission> UserGlobalPermissions { get; set; } = null!;

    public DbSet<RoleGlobalPermission> RoleGlobalPermissions { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {

        // 替換關聯式資料庫的 Annotation Provider
        optionsBuilder.ReplaceService<IRelationalAnnotationProvider, CustomSqlServerAnnotationProvider>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        base.OnModelCreating(modelBuilder);

        // 1. 全域指定預設 Schema 為 "core"
        modelBuilder.HasDefaultSchema("core");

        // 2. 將原先的 OutboxMessageConfiguration 改為 CoreOutboxMessageConfiguration
        modelBuilder.ApplyConfiguration(new CoreOutboxMessageConfiguration());

        // 2. 自動掃描同 Assembly 下的所有 IEntityTypeConfiguration
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PhysLIMSDbContext).Assembly);


        // UserLabMappingConfiguration
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(UserLabMappingConfiguration).Assembly);

        // 系統日誌 / 資安日誌 / 資料日誌已移至 SGS.Modules.LOG 的獨立日誌庫（LogDbContext），主庫不再有這三張資料表。
        // Core 組件的組態掃描仍會帶入這些實體，於此排除（對應資料表由 migration DropMainDbLogTables 移除）
        modelBuilder.Ignore<AuditLogEntity>();
        modelBuilder.Ignore<SystemLog>();
        modelBuilder.Ignore<SecurityLog>();

        // 3. 針對所有實作 ILedgerEntity 的實體自動附加 MSSQL Ledger 標註
        var ledgerEntityTypes = modelBuilder.Model.GetEntityTypes()
            .Where(t => typeof(ILedgerEntity).IsAssignableFrom(t.ClrType) && !t.ClrType.IsInterface)
            .ToList();

        //foreach (var entityType in ledgerEntityTypes)
        //{
        //    entityType.AddAnnotation("SqlServer:IsLedgerAppendOnly", true);
        //}

        // 4. Identity 相關實體 Schema 顯式對齊 "core"
        modelBuilder.Entity<IdentityUserToken<Guid>>(entity =>
        {
            entity.ToTable("AspNetUserTokens", "core");
            entity.HasKey(t => new { t.UserId, t.LoginProvider, t.Name });

            entity.Property(t => t.UserId)
                  .HasColumnType("uniqueidentifier")
                  .IsRequired();

            entity.HasOne<ApplicationUser>()
                  .WithMany()
                  .HasForeignKey(ut => ut.UserId)
                  .IsRequired()
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // 5. Identity 內建資料表與繼承欄位說明 (框架類別無法加 [Comment])
        IdentityCommentConfiguration.Apply(modelBuilder);

        // 6. 敏感個資落地加密 (ISO 27001 / 資安法)
        //    PhoneNumber 繼承自 IdentityUser 無法加 [Encrypted]，以 Fluent API 指定；不參與查詢 / 索引，可安全加密。
        //    既有明文資料可正常讀取，於下次更新時自動轉為密文。
        modelBuilder.Entity<ApplicationUser>().Property(u => u.PhoneNumber).IsEncrypted();
        modelBuilder.ApplyEncryptedProperties();

        // 7. 樂觀鎖：Core 組態於 base.OnModelCreating 之後才掃描，須於此再套用 IConcurrencyAware 之 rowversion
        modelBuilder.ApplyConcurrencyTokens();
    }
}