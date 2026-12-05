using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using SGS.Modules.PUR.Infrastructure.Entities;
using SGS.Modules.PUR.Infrastructure.Migrations;
using SGSFramework.Core.Abstractions.Outbox;
using SGSFramework.Persistent.Abstractions.Dbcontexts;

namespace SGS.Modules.PUR.Infrastructure.Dbcontexts
{
    /// <summary>PUR 模組專屬 DbContext（schema: pur）。</summary>
    public class PURDbContext : BaseDbContext<PURDbContext>
    {
        public PURDbContext(DbContextOptions<PURDbContext> options)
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

            modelBuilder.HasDefaultSchema("pur");
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(PURDbContext).Assembly);
            modelBuilder.Entity<OutboxMessage>(b => b.ToTable("OutboxMessages", "pur"));
        }
    }
}
