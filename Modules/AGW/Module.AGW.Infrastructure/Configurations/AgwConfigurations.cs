using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Infrastructure.Persistence.Extensions;

namespace SGS.Modules.AGW.Infrastructure.Configurations;

public sealed class AiUsageRecordConfiguration : IEntityTypeConfiguration<AiUsageRecord>
{
    public void Configure(EntityTypeBuilder<AiUsageRecord> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("UsageRecords", "agw");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Module).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Workload).HasMaxLength(64).IsRequired();
        builder.Property(x => x.LabId).HasMaxLength(64);
        builder.Property(x => x.ProjectId).HasMaxLength(64);
        builder.Property(x => x.UserId).HasMaxLength(64);
        builder.Property(x => x.Target).HasMaxLength(64);
        builder.Property(x => x.Model).HasMaxLength(128);
        builder.Property(x => x.RouteReason).HasMaxLength(64);
        builder.Property(x => x.TraceId).HasMaxLength(64);
        builder.Property(x => x.Cost).HasPrecision(18, 6);
        builder.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.CacheResult).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ErrorKind).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.SavedCost).HasPrecision(18, 6);
        builder.HasMany(x => x.Steps).WithOne().HasForeignKey(s => s.UsageRecordId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.TraceId);
        builder.HasIndex(x => x.OccurredAtUtc).IncludeProperties(x => new { x.Module, x.LabId, x.ProjectId, x.IsCloud, x.InputTokens, x.OutputTokens, x.Cost });
    }
}

public sealed class AiTraceStepConfiguration : IEntityTypeConfiguration<AiTraceStep>
{
    public void Configure(EntityTypeBuilder<AiTraceStep> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("TraceSteps", "agw");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Name).HasMaxLength(128).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ErrorKind).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(x => x.StartedAtUtc).IncludeProperties(x => new { x.Kind, x.Name, x.Status, x.Count });
    }
}

public sealed class AiGatewaySettingsConfiguration : IEntityTypeConfiguration<AiGatewaySettings>
{
    public void Configure(EntityTypeBuilder<AiGatewaySettings> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("GatewaySettings", "agw");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RoutingStrategy).HasMaxLength(32);
        builder.Property(x => x.GuardMode).HasMaxLength(16);
        builder.Property(x => x.CreatedBy).HasMaxLength(100).IsRequired();
        builder.Property(x => x.UpdatedBy).HasMaxLength(100);
        builder.Property(x => x.RowVersion).IsRowVersion();
    }
}

public sealed class AiBudgetConfiguration : IEntityTypeConfiguration<AiBudget>
{
    public void Configure(EntityTypeBuilder<AiBudget> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("Budgets", "agw");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Scope).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ScopeKey).HasMaxLength(64).IsRequired();
        builder.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.MonthlyCostLimit).HasPrecision(18, 6);
        builder.Property(x => x.Action).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.CreatedBy).HasMaxLength(100).IsRequired();
        builder.Property(x => x.UpdatedBy).HasMaxLength(100);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.Scope, x.ScopeKey }).IsUnique();
    }
}

public sealed class AgwOutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder) => builder.ConfigureOutboxTable("agw");
}
