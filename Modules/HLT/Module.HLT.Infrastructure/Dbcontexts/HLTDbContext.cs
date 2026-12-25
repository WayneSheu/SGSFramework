using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.HLT.Infrastructure.Entities;
using SGS.Modules.HLT.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.HLT.Infrastructure.Dbcontexts;

/// <summary>HLT 健康監控模組專屬 DbContext（schema: hlt）：探針歷史與目前狀態。</summary>
public class HLTDbContext : BaseDbContext<HLTDbContext>
{
    public HLTDbContext(DbContextOptions<HLTDbContext> options) : base(options) { }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;
    public DbSet<ProbeResult> ProbeResults { get; set; } = null!;
    public DbSet<ProbeState> ProbeStates { get; set; } = null!;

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
        modelBuilder.HasDefaultSchema("hlt");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(HLTDbContext).Assembly);
        modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "hlt"));
    }
}
