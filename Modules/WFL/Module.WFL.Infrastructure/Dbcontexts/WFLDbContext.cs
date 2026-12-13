using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGS.Modules.WFL.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.WFL.Infrastructure.Dbcontexts;

/// <summary>WFL 工作流程模組專屬 DbContext（schema: wf）：流程定義、實例、關卡、待辦、時間軸、Outbox 與組織簽核設定。</summary>
public class WFLDbContext : BaseDbContext<WFLDbContext>
{
    public WFLDbContext(DbContextOptions<WFLDbContext> options)
        : base(options)
    {
    }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;
    public DbSet<WorkflowDefinition> Definitions { get; set; } = null!;
    public DbSet<WorkflowProcess> Processes { get; set; } = null!;
    public DbSet<ApprovalStep> Steps { get; set; } = null!;
    public DbSet<ApprovalTask> Tasks { get; set; } = null!;
    public DbSet<WorkflowTimelineEntry> Timeline { get; set; } = null!;
    public DbSet<DeptManager> DeptManagers { get; set; } = null!;
    public DbSet<UserJobLevel> UserJobLevels { get; set; } = null!;
    public DbSet<UserProxy> UserProxies { get; set; } = null!;
    public DbSet<ApprovalMatrixRule> ApprovalMatrix { get; set; } = null!;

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

        modelBuilder.HasDefaultSchema("wf");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WFLDbContext).Assembly);
        modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "wf"));
    }
}
