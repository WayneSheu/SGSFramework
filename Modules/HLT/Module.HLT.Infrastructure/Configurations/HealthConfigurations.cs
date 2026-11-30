using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.HLT.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Infrastructure.Persistence.Extensions;

namespace SGS.Modules.HLT.Infrastructure.Configurations;

public sealed class ProbeResultConfiguration : IEntityTypeConfiguration<ProbeResult>
{
    public void Configure(EntityTypeBuilder<ProbeResult> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("ProbeResults", "hlt");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProbeName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Message).HasMaxLength(500);
        builder.HasIndex(x => new { x.ProbeName, x.CheckedAtUtc });
        builder.HasIndex(x => x.CheckedAtUtc);
    }
}

public sealed class ProbeStateConfiguration : IEntityTypeConfiguration<ProbeState>
{
    public void Configure(EntityTypeBuilder<ProbeState> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("ProbeStates", "hlt");
        builder.HasKey(x => x.ProbeName);
        builder.Property(x => x.ProbeName).HasMaxLength(100);
        builder.Property(x => x.LastMessage).HasMaxLength(500);
    }
}

public sealed class HltOutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder) => builder.ConfigureOutboxTable("hlt");
}
