using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.REQ.Infrastructure.Entities;

namespace SGS.Modules.REQ.Infrastructure.Configurations;

internal static class ReqSchema
{
    public const string Name = "req";
}

public sealed class RequirementDocumentConfiguration : IEntityTypeConfiguration<RequirementDocument>
{
    public void Configure(EntityTypeBuilder<RequirementDocument> b)
    {
        b.ToTable("RequirementDocuments", ReqSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.DocumentNo).HasMaxLength(32).IsRequired();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.CustomerName).HasMaxLength(200);
        b.Property(x => x.SourceFileName).HasMaxLength(260);
        b.Property(x => x.SchemaVersion).HasMaxLength(16).IsRequired();
        b.Property(x => x.DeploymentMode).HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.DataJson).IsRequired();
        b.Property(x => x.SubmittedHash).HasMaxLength(64).IsFixedLength();
        b.Property(x => x.ReviewersJson).HasMaxLength(1000);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => x.DocumentNo).IsUnique().HasDatabaseName("UQ_RequirementDocuments_DocumentNo");
        b.HasIndex(x => new { x.Status, x.CreatedAtUtc }).HasDatabaseName("IX_RequirementDocuments_Status");
        b.HasIndex(x => x.ProjectId);
        b.HasMany(x => x.Items).WithOne(x => x.Document).HasForeignKey(x => x.RequirementDocId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Clarifications).WithOne(x => x.Document).HasForeignKey(x => x.RequirementDocId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class RequirementItemConfiguration : IEntityTypeConfiguration<RequirementItem>
{
    public void Configure(EntityTypeBuilder<RequirementItem> b)
    {
        b.ToTable("RequirementItems", ReqSchema.Name, t =>
            t.HasCheckConstraint("CK_RequirementItems_AmbiguityScore", "[AmbiguityScore] BETWEEN 1 AND 5"));
        b.HasKey(x => x.Id);
        b.Property(x => x.ItemCode).HasMaxLength(32).IsRequired();
        b.Property(x => x.Category).HasConversion<byte>();
        b.Property(x => x.MoscowPriority).HasConversion<byte>();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).IsRequired();
        b.Property(x => x.SourceRef).HasMaxLength(128);
        b.Property(x => x.OptimisticDays).HasPrecision(9, 2);
        b.Property(x => x.MostLikelyDays).HasPrecision(9, 2);
        b.Property(x => x.PessimisticDays).HasPrecision(9, 2);
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => new { x.RequirementDocId, x.ItemCode }).IsUnique();
        b.HasIndex(x => new { x.RequirementDocId, x.AmbiguityScore }).HasDatabaseName("IX_RequirementItems_AmbiguityScore");
    }
}

public sealed class RequirementClarificationConfiguration : IEntityTypeConfiguration<RequirementClarification>
{
    public void Configure(EntityTypeBuilder<RequirementClarification> b)
    {
        b.ToTable("RequirementClarifications", ReqSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.TargetDimension).HasMaxLength(32).IsRequired();
        b.Property(x => x.QuestionText).HasMaxLength(1000).IsRequired();
        b.Property(x => x.ScenarioOptionsJson).IsRequired();
        b.Property(x => x.DefaultQuoteAssumption).HasMaxLength(1000).IsRequired();
        b.Property(x => x.SelectedOption).HasMaxLength(16);
        b.Property(x => x.ResolutionStatus).HasConversion<byte>();
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => new { x.RequirementDocId, x.ResolutionStatus }).HasDatabaseName("IX_Clarifications_Doc_Status");
    }
}

public sealed class RequirementBaselineConfiguration : IEntityTypeConfiguration<RequirementBaseline>
{
    public void Configure(EntityTypeBuilder<RequirementBaseline> b)
    {
        // 有 trigger 的資料表：EF 不可使用 OUTPUT 子句取回值
        b.ToTable("RequirementBaselines", ReqSchema.Name, t => t.HasTrigger("TR_RequirementBaselines_Immutable"));
        b.HasKey(x => x.Id);
        b.Property(x => x.CanonicalPayloadJson).IsRequired();
        b.Property(x => x.Sha256Hash).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        b.Property(x => x.ApprovalsJson).IsRequired();
        b.Property(x => x.FrozenBy).HasMaxLength(256).IsRequired();
        b.Property(x => x.VectorWorkspace).HasMaxLength(64).IsRequired();
        b.Property(x => x.VectorSyncStatus).HasConversion<byte>();
        b.Property(x => x.VectorDocId).HasMaxLength(128);
        b.Property(x => x.VectorSyncError).HasMaxLength(500);
        b.HasIndex(x => new { x.RequirementDocId, x.BaselineVersion }).IsUnique();
        b.HasIndex(x => x.Sha256Hash).IsUnique().HasDatabaseName("UQ_RequirementBaselines_Sha256Hash");
        b.HasIndex(x => x.VectorSyncStatus);
    }
}

public sealed class RequirementSignoffConfiguration : IEntityTypeConfiguration<RequirementSignoff>
{
    public void Configure(EntityTypeBuilder<RequirementSignoff> b)
    {
        b.ToTable("RequirementSignoffs", ReqSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.ContentHash).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        b.Property(x => x.Role).HasConversion<byte>();
        b.Property(x => x.Decision).HasConversion<byte>();
        b.Property(x => x.UserName).HasMaxLength(256).IsRequired();
        b.Property(x => x.Comment).HasMaxLength(500);
        // 同一內容雜湊每個角色只能簽一次（防重複簽核）
        b.HasIndex(x => new { x.RequirementDocId, x.ContentHash, x.Role }).IsUnique();
    }
}

public sealed class RequirementAuditHistoryConfiguration : IEntityTypeConfiguration<RequirementAuditHistory>
{
    public void Configure(EntityTypeBuilder<RequirementAuditHistory> b)
    {
        b.ToTable("RequirementAuditHistories", ReqSchema.Name, t => t.HasTrigger("TR_RequirementAuditHistories_AppendOnly"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityColumn();
        b.Property(x => x.Action).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Actor).HasMaxLength(256).IsRequired();
        b.Property(x => x.BeforeHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
        b.Property(x => x.AfterHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
        b.Property(x => x.TraceId).HasMaxLength(64);
        b.HasIndex(x => new { x.RequirementDocId, x.OccurredAtUtc });
    }
}

public sealed class RequirementAiJobConfiguration : IEntityTypeConfiguration<RequirementAiJob>
{
    public void Configure(EntityTypeBuilder<RequirementAiJob> b)
    {
        b.ToTable("AiJobs", ReqSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<byte>();
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.InputHash).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        b.Property(x => x.IdempotencyKey).HasMaxLength(64);
        b.Property(x => x.ParametersJson).IsRequired();
        b.Property(x => x.RequestedBy).HasMaxLength(256).IsRequired();
        b.Property(x => x.Model).HasMaxLength(128);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.Property(x => x.ResultSummary).HasMaxLength(1000);
        b.HasIndex(x => new { x.RequestedByUserId, x.IdempotencyKey }).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
        b.HasIndex(x => new { x.RequirementDocId, x.RequestedAtUtc });
        b.HasIndex(x => x.Status);
    }
}

public sealed class RequirementArtifactConfiguration : IEntityTypeConfiguration<RequirementArtifact>
{
    public void Configure(EntityTypeBuilder<RequirementArtifact> b)
    {
        b.ToTable("Artifacts", ReqSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<byte>();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Content).IsRequired();
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => new { x.RequirementDocId, x.Kind });
    }
}

public sealed class ScopeCreepFindingConfiguration : IEntityTypeConfiguration<ScopeCreepFinding>
{
    public void Configure(EntityTypeBuilder<ScopeCreepFinding> b)
    {
        b.ToTable("ScopeCreepFindings", ReqSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.SourceKind).HasConversion<byte>();
        b.Property(x => x.SourceRef).HasMaxLength(128);
        b.Property(x => x.Excerpt).HasMaxLength(2000).IsRequired();
        b.Property(x => x.MatchedItemCodes).HasMaxLength(500);
        b.Property(x => x.Verdict).HasConversion<byte>();
        b.Property(x => x.Rationale).HasMaxLength(2000).IsRequired();
        b.Property(x => x.Disposition).HasConversion<byte>();
        b.Property(x => x.ChangeRequestNo).HasMaxLength(32);
        b.Property(x => x.CreatedBy).HasMaxLength(256);
        b.Property(x => x.UpdatedBy).HasMaxLength(256);
        b.HasIndex(x => new { x.RequirementDocId, x.Disposition });
    }
}

public sealed class RequirementPushConfiguration : IEntityTypeConfiguration<RequirementPush>
{
    public void Configure(EntityTypeBuilder<RequirementPush> b)
    {
        b.ToTable("Pushes", ReqSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.Target).HasConversion<byte>();
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.PayloadJson).IsRequired();
        b.Property(x => x.Error).HasMaxLength(1000);
        b.Property(x => x.RequestedBy).HasMaxLength(256).IsRequired();
        b.HasIndex(x => new { x.BaselineId, x.Target });
    }
}
