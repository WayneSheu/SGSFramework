using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.Example.Infrastructure.Entities;

namespace SGS.Modules.Example.Infrastructure.Configurations
{
    public sealed class SampleAttachmentEntityConfiguration : IEntityTypeConfiguration<SampleAttachmentEntity>
    {
        public void Configure(EntityTypeBuilder<SampleAttachmentEntity> builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ToTable("SampleAttachments", "example");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();

            builder.Property(x => x.OriginalFileName).IsRequired().HasMaxLength(SampleAttachmentEntity.FileNameMaxLength);
            builder.Property(x => x.ContentType).IsRequired().HasMaxLength(SampleAttachmentEntity.ContentTypeMaxLength);
            builder.Property(x => x.Sha256).IsRequired().HasMaxLength(SampleAttachmentEntity.Sha256Length);

            builder.Property(x => x.CreatedBy).HasMaxLength(256).IsRequired();
            builder.Property(x => x.UpdatedBy).HasMaxLength(256);
            builder.Property(x => x.DeletedBy).HasMaxLength(256);

            // 所屬範例；不建立導覽屬性，避免實體互相牽制
            builder.HasOne<SampleEntity>()
                   .WithMany()
                   .HasForeignKey(x => x.SampleId)
                   .OnDelete(DeleteBehavior.Restrict);

            builder.HasIndex(x => x.SampleId).HasDatabaseName("IX_SampleAttachments_SampleId");
            builder.HasIndex(x => x.FileId).IsUnique().HasDatabaseName("UX_SampleAttachments_FileId");
        }
    }
}
