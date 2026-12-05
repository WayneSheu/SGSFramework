using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.Example.Infrastructure.Entities;

namespace SGS.Modules.Example.Infrastructure.Configurations
{
    public sealed class SampleEntityConfiguration : IEntityTypeConfiguration<SampleEntity>
    {
        public void Configure(EntityTypeBuilder<SampleEntity> builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ToTable("Samples", "example");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedOnAdd();

            builder.Property(x => x.Code).IsRequired().HasMaxLength(SampleEntity.CodeMaxLength);
            builder.Property(x => x.Name).IsRequired().HasMaxLength(SampleEntity.NameMaxLength);
            builder.Property(x => x.Description).HasMaxLength(SampleEntity.DescriptionMaxLength);
            builder.Property(x => x.IsActive).IsRequired().HasDefaultValue(true);

            builder.Property(x => x.CreatedBy).HasMaxLength(256).IsRequired();
            builder.Property(x => x.UpdatedBy).HasMaxLength(256);
            builder.Property(x => x.DeletedBy).HasMaxLength(256);

            // 軟刪除後允許重用代碼：唯一索引僅計未刪除資料
            builder.HasIndex(x => x.Code)
                   .IsUnique()
                   .HasDatabaseName("UX_Samples_Code")
                   .HasFilter("[IsDeleted] = 0");

            // 「未刪除」全域查詢過濾由 BaseDbContext.ApplySoftDeleteFilters 對 ISoftDeletable 自動套用
        }
    }
}
