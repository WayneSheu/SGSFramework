using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.NTF.Infrastructure.Entities;
using SGS.Modules.NTF.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.NTF.Infrastructure.Dbcontexts;

/// <summary>NTF 通知中心模組專屬 DbContext（schema: ntf）：使用者通知與 Web Push 訂閱。</summary>
public class NTFDbContext : BaseDbContext<NTFDbContext>
{
    public NTFDbContext(DbContextOptions<NTFDbContext> options) : base(options) { }

    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;
    public DbSet<UserNotification> UserNotifications { get; set; } = null!;
    public DbSet<PushSubscription> PushSubscriptions { get; set; } = null!;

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
        modelBuilder.HasDefaultSchema("ntf");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NTFDbContext).Assembly);
        modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "ntf"));
    }
}
