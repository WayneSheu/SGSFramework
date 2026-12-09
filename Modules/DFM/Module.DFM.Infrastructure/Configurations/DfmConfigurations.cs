using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.DFM.Infrastructure.Entities;

namespace SGS.Modules.DFM.Infrastructure.Configurations;

public sealed class FormDefinitionConfiguration : IEntityTypeConfiguration<FormDefinition>
{
    public void Configure(EntityTypeBuilder<FormDefinition> b)
    {
        b.ToTable("FormDefinitions", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(50).IsRequired();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.CategoryCode).HasMaxLength(50);
        b.Property(x => x.AllowedRoles).HasMaxLength(500);
        b.Property(x => x.DocNoPrefix).HasMaxLength(20).IsRequired();
        b.Property(x => x.DocNoDateFormat).HasMaxLength(20);
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => new { x.IsEnabled, x.CategoryCode });
    }
}

public sealed class FormVersionConfiguration : IEntityTypeConfiguration<FormVersion>
{
    public void Configure(EntityTypeBuilder<FormVersion> b)
    {
        b.ToTable("FormVersions", "dfm", t => t.HasCheckConstraint("CK_FormVersions_SchemaJson", "[SchemaJson] IS NULL OR ISJSON([SchemaJson]) = 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.BuilderJson).IsRequired();
        b.Property(x => x.SchemaHash).HasMaxLength(64).IsUnicode(false);
        b.Property(x => x.ChangeNote).HasMaxLength(500);
        b.Property(x => x.SubmittedBy).HasMaxLength(256);
        b.Property(x => x.ReviewedBy).HasMaxLength(256);
        b.Property(x => x.SubmittedById).HasMaxLength(128);
        b.Property(x => x.ReviewedById).HasMaxLength(128);
        b.Property(x => x.ReviewComment).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.FormDefinitionId, x.VersionNumber }).IsUnique();
        b.HasIndex(x => new { x.Status, x.SubmittedAtUtc });
        b.HasOne<FormDefinition>().WithMany().HasForeignKey(x => x.FormDefinitionId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FormSubmissionConfiguration : IEntityTypeConfiguration<FormSubmission>
{
    public void Configure(EntityTypeBuilder<FormSubmission> b)
    {
        b.ToTable("FormSubmissions", "dfm", t => t.HasCheckConstraint("CK_FormSubmissions_DataJson", "ISJSON([DataJson]) = 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.FormCode).HasMaxLength(50).IsRequired();
        b.Property(x => x.DocumentNo).HasMaxLength(60);
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.DataJson).IsRequired();
        b.Property(x => x.OwnerId).HasMaxLength(100).IsRequired();
        b.Property(x => x.OwnerName).HasMaxLength(256).IsRequired();
        b.Property(x => x.VoidReason).HasMaxLength(500);
        b.Property(x => x.VoidedBy).HasMaxLength(256);
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => x.DocumentNo).IsUnique().HasFilter("[DocumentNo] IS NOT NULL");
        b.HasIndex(x => new { x.FormDefinitionId, x.Status, x.SubmittedAtUtc });
        b.HasIndex(x => new { x.OwnerId, x.Status });
        b.HasOne<FormDefinition>().WithMany().HasForeignKey(x => x.FormDefinitionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FormVersion>().WithMany().HasForeignKey(x => x.FormVersionId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FormSubmissionHistoryConfiguration : IEntityTypeConfiguration<FormSubmissionHistory>
{
    public void Configure(EntityTypeBuilder<FormSubmissionHistory> b)
    {
        b.ToTable("FormSubmissionHistory", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.Action).HasMaxLength(20).IsRequired();
        b.Property(x => x.Actor).HasMaxLength(256).IsRequired();
        b.Property(x => x.ChangedFields).HasMaxLength(2000);
        b.Property(x => x.Note).HasMaxLength(500);
        b.HasIndex(x => new { x.SubmissionId, x.AtUtc });
        b.HasOne<FormSubmission>().WithMany().HasForeignKey(x => x.SubmissionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FormSubmissionFileConfiguration : IEntityTypeConfiguration<FormSubmissionFile>
{
    public void Configure(EntityTypeBuilder<FormSubmissionFile> b)
    {
        b.ToTable("FormSubmissionFiles", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.FieldKey).HasMaxLength(64).IsUnicode(false).IsRequired();
        b.Property(x => x.FileName).HasMaxLength(260).IsRequired();
        b.Property(x => x.ContentType).HasMaxLength(128).IsUnicode(false).IsRequired();
        b.HasIndex(x => x.FileId).IsUnique();
        b.HasIndex(x => x.SubmissionId);
        b.HasOne<FormSubmission>().WithMany().HasForeignKey(x => x.SubmissionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FormSubmissionIndexConfiguration : IEntityTypeConfiguration<FormSubmissionIndex>
{
    public void Configure(EntityTypeBuilder<FormSubmissionIndex> b)
    {
        b.ToTable("FormSubmissionIndex", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.FieldKey).HasMaxLength(64).IsUnicode(false).IsRequired();
        b.Property(x => x.StringValue).HasMaxLength(400);
        b.Property(x => x.NumberValue).HasPrecision(38, 10);
        b.Property(x => x.DateValue).HasColumnType("datetime2");
        b.HasIndex(x => new { x.FormDefinitionId, x.FieldKey, x.StringValue });
        b.HasIndex(x => new { x.FormDefinitionId, x.FieldKey, x.NumberValue });
        b.HasIndex(x => new { x.FormDefinitionId, x.FieldKey, x.DateValue });
        b.HasIndex(x => x.SubmissionId);
        b.HasOne<FormSubmission>().WithMany().HasForeignKey(x => x.SubmissionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FormDocumentSequenceConfiguration : IEntityTypeConfiguration<FormDocumentSequence>
{
    public void Configure(EntityTypeBuilder<FormDocumentSequence> b)
    {
        b.ToTable("FormDocumentSequences", "dfm");
        b.HasKey(x => new { x.FormDefinitionId, x.Period });
        b.Property(x => x.Period).HasMaxLength(20).IsUnicode(false);
        b.Property(x => x.LastValue).IsConcurrencyToken();
    }
}

public sealed class FormTemplateConfiguration : IEntityTypeConfiguration<FormTemplate>
{
    public void Configure(EntityTypeBuilder<FormTemplate> b)
    {
        b.ToTable("FormTemplates", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.CategoryCode).HasMaxLength(50);
        b.Property(x => x.BuilderJson).IsRequired();
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => x.Name).IsUnique();
    }
}

public sealed class FormReportTemplateConfiguration : IEntityTypeConfiguration<FormReportTemplate>
{
    public void Configure(EntityTypeBuilder<FormReportTemplate> b)
    {
        b.ToTable("FormReportTemplates", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.FileName).HasMaxLength(260).IsRequired();
        b.Property(x => x.Content).IsRequired();
        b.Property(x => x.VersionNote).HasMaxLength(500);
        b.Property(x => x.VersionCreatedBy).HasMaxLength(256);
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => new { x.FormDefinitionId, x.Name }).IsUnique();
        b.HasOne<FormDefinition>().WithMany().HasForeignKey(x => x.FormDefinitionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FormReportTemplateVersionConfiguration : IEntityTypeConfiguration<FormReportTemplateVersion>
{
    public void Configure(EntityTypeBuilder<FormReportTemplateVersion> b)
    {
        b.ToTable("FormReportTemplateVersions", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.FileName).HasMaxLength(260).IsRequired();
        b.Property(x => x.Content).IsRequired();
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => new { x.TemplateId, x.VersionNumber }).IsUnique();
        b.HasOne<FormReportTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FormLookupItemConfiguration : IEntityTypeConfiguration<FormLookupItem>
{
    public void Configure(EntityTypeBuilder<FormLookupItem> b)
    {
        b.ToTable("LookupItems", "dfm");
        b.HasKey(x => x.Id);
        b.Property(x => x.ListCode).HasMaxLength(50).IsRequired();
        b.Property(x => x.ParentValue).HasMaxLength(100);
        b.Property(x => x.Value).HasMaxLength(100).IsRequired();
        b.Property(x => x.Label).HasMaxLength(200).IsRequired();
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => new { x.ListCode, x.ParentValue, x.Value }).IsUnique().HasFilter(null);
        b.HasIndex(x => new { x.ListCode, x.IsEnabled, x.SortOrder });
    }
}
