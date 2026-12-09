using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGS.Modules.DFM.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.DFM.Infrastructure.Dbcontexts;

/// <summary>DFM 動態表單模組專屬 DbContext（schema: dfm）：表單、版本、填寫紀錄、異動軌跡、查詢索引、範本與選項清單。</summary>
public class DFMDbContext : BaseDbContext<DFMDbContext>
{
    public DFMDbContext(DbContextOptions<DFMDbContext> options)
        : base(options)
    {
    }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;

    public DbSet<FormDefinition> FormDefinitions { get; set; } = null!;

    public DbSet<FormVersion> FormVersions { get; set; } = null!;

    public DbSet<FormSubmission> Submissions { get; set; } = null!;

    public DbSet<FormSubmissionHistory> SubmissionHistory { get; set; } = null!;

    public DbSet<FormSubmissionIndex> SubmissionIndex { get; set; } = null!;

    public DbSet<FormDocumentSequence> DocumentSequences { get; set; } = null!;

    public DbSet<FormSubmissionFile> SubmissionFiles { get; set; } = null!;

    public DbSet<FormTemplate> Templates { get; set; } = null!;

    public DbSet<FormReportTemplate> ReportTemplates { get; set; } = null!;

    public DbSet<FormReportTemplateVersion> ReportTemplateVersions { get; set; } = null!;

    public DbSet<FormLookupItem> LookupItems { get; set; } = null!;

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

        modelBuilder.HasDefaultSchema("dfm");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(DFMDbContext).Assembly);
        modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "dfm"));
    }
}
