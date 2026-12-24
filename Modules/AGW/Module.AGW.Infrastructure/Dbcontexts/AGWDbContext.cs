using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGS.Modules.AGW.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.AGW.Infrastructure.Dbcontexts;

/// <summary>AGW AI 閘道模組專屬 DbContext（schema: agw）：用量紀錄與預算。</summary>
public class AGWDbContext : BaseDbContext<AGWDbContext>
{
    public AGWDbContext(DbContextOptions<AGWDbContext> options) : base(options) { }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;
    public DbSet<AiUsageRecord> UsageRecords { get; set; } = null!;
    public DbSet<AiBudget> Budgets { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        base.OnConfiguring(optionsBuilder);
        optionsBuilder.ReplaceService<IMigrationsAssembly, PluginMigrationsAssembly>();
        optionsBuilder.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("agw");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AGWDbContext).Assembly);
        modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "agw"));
    }
}
