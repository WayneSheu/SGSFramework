using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGS.Modules.REQ.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.REQ.Infrastructure.Dbcontexts;

/// <summary>
/// REQ AI 需求分析模組專屬 DbContext（schema: req）：需求文件、條目、澄清題、凍結基準、會簽、稽核歷程、AI 作業、產物、範疇偵測與下游推送。
/// </summary>
public class REQDbContext : BaseDbContext<REQDbContext>
{
    public REQDbContext(DbContextOptions<REQDbContext> options)
        : base(options)
    {
    }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;

    public DbSet<RequirementDocument> Documents { get; set; } = null!;

    public DbSet<RequirementItem> Items { get; set; } = null!;

    public DbSet<RequirementClarification> Clarifications { get; set; } = null!;

    public DbSet<RequirementBaseline> Baselines { get; set; } = null!;

    public DbSet<RequirementSignoff> Signoffs { get; set; } = null!;

    public DbSet<RequirementAuditHistory> AuditHistories { get; set; } = null!;

    public DbSet<RequirementAiJob> AiJobs { get; set; } = null!;

    public DbSet<RequirementArtifact> Artifacts { get; set; } = null!;

    public DbSet<ScopeCreepFinding> ScopeFindings { get; set; } = null!;

    public DbSet<RequirementPush> Pushes { get; set; } = null!;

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

        modelBuilder.HasDefaultSchema("req");

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(REQDbContext).Assembly);

        modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "req"));
    }
}
