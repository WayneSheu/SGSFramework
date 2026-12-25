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
        // 全域慣例會把 Enum 轉成字串；本表欄位為 int（0/1/2），須明確指定，否則寫入 'Healthy' 會轉換失敗（HTTP 500）
        builder.Property(x => x.Status).HasConversion<int>();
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
        builder.Property(x => x.Status).HasConversion<int>(); // 同 ProbeResult：覆蓋「Enum 轉字串」全域慣例，欄位為 int
    }
}

public sealed class HltOutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder) => builder.ConfigureOutboxTable("hlt");
}
