using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.XXX1.Infrastructure.Entities;
using SGS.Modules.XXX1.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.XXX1.Infrastructure.Dbcontexts
{
    /// <summary>XXX1 模組專屬 DbContext（schema: xxx1）。</summary>
    public class XXX1DbContext : BaseDbContext<XXX1DbContext>
    {
        public XXX1DbContext(DbContextOptions<XXX1DbContext> options)
            : base(options)
        {
        }

        public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;

        public DbSet<SampleEntity> Samples { get; set; } = null!;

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

            modelBuilder.HasDefaultSchema("xxx1");
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(XXX1DbContext).Assembly);
            modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "xxx1"));
        }
    }
}
