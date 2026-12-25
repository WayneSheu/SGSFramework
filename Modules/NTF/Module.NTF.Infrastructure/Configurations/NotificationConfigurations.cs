using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.NTF.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Infrastructure.Persistence.Extensions;

namespace SGS.Modules.NTF.Infrastructure.Configurations;

/// <summary>欄位長度上限（Application 層截斷時共用）</summary>
public static class NotificationFieldLimits
{
    public const int UserId = 64;
    public const int Category = 32;
    public const int Title = 200;
    public const int Message = 2000;
    public const int Url = 500;
    public const int SourceModule = 64;
    public const int SourceRef = 128;
    public const int DedupKey = 200;
    public const int Endpoint = 2048;
    public const int EndpointHash = 64;
    public const int Key = 256;
    public const int UserAgent = 256;
}

public sealed class UserNotificationConfiguration : IEntityTypeConfiguration<UserNotification>
{
    public void Configure(EntityTypeBuilder<UserNotification> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("UserNotifications", "ntf");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(NotificationFieldLimits.UserId).IsRequired();
        builder.Property(x => x.Category).HasMaxLength(NotificationFieldLimits.Category).IsRequired();
        builder.Property(x => x.Title).HasMaxLength(NotificationFieldLimits.Title).IsRequired();
        builder.Property(x => x.Message).HasMaxLength(NotificationFieldLimits.Message).IsRequired();
        builder.Property(x => x.Url).HasMaxLength(NotificationFieldLimits.Url);
        builder.Property(x => x.SourceModule).HasMaxLength(NotificationFieldLimits.SourceModule);
        builder.Property(x => x.SourceRef).HasMaxLength(NotificationFieldLimits.SourceRef);
        builder.Property(x => x.DedupKey).HasMaxLength(NotificationFieldLimits.DedupKey);

        // 未讀清單 / 未讀數 / 過期清理
        builder.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAtUtc });
        // 清理排程依建立時間掃描
        builder.HasIndex(x => x.CreatedAtUtc);
        // 去重：同一使用者相同去重鍵只保留一筆
        builder.HasIndex(x => new { x.UserId, x.DedupKey })
            .IsUnique()
            .HasFilter("[DedupKey] IS NOT NULL");
    }
}

public sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("PushSubscriptions", "ntf");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(NotificationFieldLimits.UserId).IsRequired();
        builder.Property(x => x.Endpoint).HasMaxLength(NotificationFieldLimits.Endpoint).IsRequired();
        builder.Property(x => x.EndpointHash).HasMaxLength(NotificationFieldLimits.EndpointHash).IsUnicode(false).IsRequired();
        builder.Property(x => x.P256dh).HasMaxLength(NotificationFieldLimits.Key).IsUnicode(false).IsRequired();
        builder.Property(x => x.Auth).HasMaxLength(NotificationFieldLimits.Key).IsUnicode(false).IsRequired();
        builder.Property(x => x.UserAgent).HasMaxLength(NotificationFieldLimits.UserAgent);

        builder.HasIndex(x => x.EndpointHash).IsUnique();
        builder.HasIndex(x => x.UserId);
    }
}

public sealed class NtfOutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder) => builder.ConfigureOutboxTable("ntf");
}
