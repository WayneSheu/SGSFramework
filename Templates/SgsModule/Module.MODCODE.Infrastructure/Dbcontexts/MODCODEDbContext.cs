using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.MODCODE.Infrastructure.Entities;
using SGS.Modules.MODCODE.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.MODCODE.Infrastructure.Dbcontexts;

/// <summary>MODCODE 模組專屬 DbContext（schema: modlower）。</summary>
public class MODCODEDbContext : BaseDbContext<MODCODEDbContext>
{
    public MODCODEDbContext(DbContextOptions<MODCODEDbContext> options)
        : base(options)
    {
    }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;

    public DbSet<SampleEntity> Samples { get; set; } = null!;

    public DbSet<SampleAttachmentEntity> SampleAttachments { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);

        base.OnConfiguring(optionsBuilder);

        // 替換 EF Core 內部的 IMigrationsAssembly 為外掛動態載入強化版
        optionsBuilder.ReplaceService<IMigrationsAssembly, PluginMigrationsAssembly>();

        optionsBuilder.ConfigureWarnings(warnings =>
            warnings.Ignore(RelationalEventId.PendingModelChangesWarning));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("modlower");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(MODCODEDbContext).Assembly);
        modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "modlower"));
    }
}
