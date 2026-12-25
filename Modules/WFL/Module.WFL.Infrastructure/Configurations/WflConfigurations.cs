using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGS.Modules.WFL.Infrastructure.Entities;

namespace SGS.Modules.WFL.Infrastructure.Configurations;

public static class WflFieldLimits
{
    public const int UserId = 128;
    public const int UserName = 256;
    public const int DefinitionKey = 100;
    public const int Module = 32;
    public const int BusinessKey = 64;
    public const int Title = 200;
    public const int Url = 500;
    public const int NodeId = 100;
    public const int Comment = 1000;
}

public sealed class WorkflowDefinitionConfiguration : IEntityTypeConfiguration<WorkflowDefinition>
{
    public void Configure(EntityTypeBuilder<WorkflowDefinition> b)
    {
        b.ToTable("WorkflowDefinitions", "wf", t => t.HasCheckConstraint("CK_WorkflowDefinitions_Json", "ISJSON([DefinitionJson]) = 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.DefinitionKey).HasMaxLength(WflFieldLimits.DefinitionKey).IsUnicode(false).IsRequired();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.BusinessModule).HasMaxLength(WflFieldLimits.Module);
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.DefinitionJson).IsRequired();
        b.Property(x => x.ChangeNote).HasMaxLength(500);
        b.Property(x => x.SubmittedById).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.SubmittedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.ReviewedById).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.ReviewedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.ReviewComment).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.UpdatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.DefinitionKey, x.Version }).IsUnique();
        // 每個定義鍵同時只能有一個已發佈版本
        b.HasIndex(x => x.DefinitionKey).IsUnique().HasFilter("[Status] = 2").HasDatabaseName("UQ_WorkflowDefinitions_Published");
    }
}

public sealed class WorkflowProcessConfiguration : IEntityTypeConfiguration<WorkflowProcess>
{
    public void Configure(EntityTypeBuilder<WorkflowProcess> b)
    {
        b.ToTable("WorkflowProcess", "wf", t => t.HasCheckConstraint("CK_WorkflowProcess_Variables", "ISJSON([VariablesJson]) = 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.DefinitionKey).HasMaxLength(WflFieldLimits.DefinitionKey).IsUnicode(false).IsRequired();
        b.Property(x => x.BusinessModule).HasMaxLength(WflFieldLimits.Module).IsRequired();
        b.Property(x => x.BusinessKey).HasMaxLength(WflFieldLimits.BusinessKey).IsRequired();
        b.Property(x => x.Title).HasMaxLength(WflFieldLimits.Title).IsRequired();
        b.Property(x => x.BusinessUrl).HasMaxLength(WflFieldLimits.Url);
        b.Property(x => x.InitiatorUserId).HasMaxLength(WflFieldLimits.UserId).IsRequired();
        b.Property(x => x.InitiatorName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.CurrentNodeId).HasMaxLength(WflFieldLimits.NodeId);
        b.Property(x => x.VariablesJson).IsRequired();
        b.Property(x => x.FinalComment).HasMaxLength(WflFieldLimits.Comment);
        b.Property(x => x.DecidedByUserId).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.DecidedByName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.RowVersion).IsRowVersion();
        // 防止同一張業務單重複起單
        b.HasIndex(x => new { x.BusinessModule, x.BusinessKey }).IsUnique().HasFilter("[Status] = 1").HasDatabaseName("UQ_WorkflowProcess_BusinessKey_Active");
        b.HasIndex(x => new { x.BusinessModule, x.BusinessKey, x.CreatedAtUtc });
        b.HasIndex(x => x.PreviousProcessId).HasFilter("[PreviousProcessId] IS NOT NULL");
        b.Property(x => x.ParentNodeId).HasMaxLength(WflFieldLimits.NodeId);
        b.HasIndex(x => new { x.ParentProcessId, x.ParentNodeId }).HasFilter("[ParentProcessId] IS NOT NULL").HasDatabaseName("IX_WorkflowProcess_Parent");
        b.HasIndex(x => new { x.InitiatorUserId, x.Status }).IncludeProperties(x => new { x.BusinessKey, x.CreatedAtUtc });
        b.HasOne<WorkflowDefinition>().WithMany().HasForeignKey(x => x.DefinitionId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ApprovalStepConfiguration : IEntityTypeConfiguration<ApprovalStep>
{
    public void Configure(EntityTypeBuilder<ApprovalStep> b)
    {
        b.ToTable("ApprovalSteps", "wf");
        b.HasKey(x => x.Id);
        b.Property(x => x.NodeId).HasMaxLength(WflFieldLimits.NodeId).IsRequired();
        b.Property(x => x.StepName).HasMaxLength(100).IsRequired();
        b.Property(x => x.SignMode).HasConversion<byte>();
        b.Property(x => x.Status).HasConversion<byte>();
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.ProcessId, x.StepOrder }).IsUnique().IncludeProperties(x => new { x.NodeId, x.Status, x.SignMode });
        b.HasOne<WorkflowProcess>().WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ApprovalTaskConfiguration : IEntityTypeConfiguration<ApprovalTask>
{
    public void Configure(EntityTypeBuilder<ApprovalTask> b)
    {
        b.ToTable("ApprovalTasks", "wf");
        b.HasKey(x => x.Id);
        b.Property(x => x.TaskType).HasConversion<byte>();
        b.Property(x => x.Action).HasConversion<byte>();
        b.Property(x => x.AssigneeUserId).HasMaxLength(WflFieldLimits.UserId).IsRequired();
        b.Property(x => x.AssigneeName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.ProxyUserId).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.ProxyName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.ActualUserId).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.ActualName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.Comment).HasMaxLength(WflFieldLimits.Comment);
        b.Property(x => x.TransferredFromUserId).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.TransferredFromName).HasMaxLength(WflFieldLimits.UserName);
        // 巡檢只做索引查詢：待處理且已到提醒／升級時間者
        b.HasIndex(x => x.NextRemindAtUtc).HasFilter("[Action] = 0 AND [NextRemindAtUtc] IS NOT NULL").HasDatabaseName("IX_ApprovalTasks_NextRemind");
        b.HasIndex(x => x.EscalateAtUtc).HasFilter("[Action] = 0 AND [EscalateAtUtc] IS NOT NULL AND [EscalatedAtUtc] IS NULL").HasDatabaseName("IX_ApprovalTasks_Escalate");
        b.HasIndex(x => new { x.AssigneeUserId, x.Action }).IncludeProperties(x => new { x.StepId, x.TaskType, x.DueAtUtc }).HasDatabaseName("IX_ApprovalTasks_Inbox");
        b.HasIndex(x => new { x.ProxyUserId, x.Action }).HasFilter("[ProxyUserId] IS NOT NULL").HasDatabaseName("IX_ApprovalTasks_ProxyInbox");
        b.HasIndex(x => new { x.StepId, x.TaskType, x.SequenceNo });
        b.HasIndex(x => x.ProcessId);
        b.HasOne<ApprovalStep>().WithMany().HasForeignKey(x => x.StepId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ApprovalTask>().WithMany().HasForeignKey(x => x.ParentTaskId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class WorkflowTimelineEntryConfiguration : IEntityTypeConfiguration<WorkflowTimelineEntry>
{
    public void Configure(EntityTypeBuilder<WorkflowTimelineEntry> b)
    {
        b.ToTable("WorkflowTimeline", "wf");
        b.HasKey(x => x.Id);
        b.Property(x => x.EventType).HasMaxLength(32).IsUnicode(false).IsRequired();
        b.Property(x => x.NodeId).HasMaxLength(WflFieldLimits.NodeId);
        b.Property(x => x.StepName).HasMaxLength(100);
        b.Property(x => x.ActorUserId).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.ActorName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.OnBehalfOfUserId).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.OnBehalfOfName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.Comment).HasMaxLength(WflFieldLimits.Comment);
        b.HasIndex(x => new { x.ProcessId, x.OccurredAtUtc });
        b.HasOne<WorkflowProcess>().WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class DeptManagerConfiguration : IEntityTypeConfiguration<DeptManager>
{
    public void Configure(EntityTypeBuilder<DeptManager> b)
    {
        b.ToTable("DeptManagers", "wf");
        b.HasKey(x => x.Id);
        b.Property(x => x.ManagerUserId).HasMaxLength(WflFieldLimits.UserId).IsRequired();
        b.Property(x => x.ManagerName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.CreatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.UpdatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.HasIndex(x => x.OrganizationId).IsUnique();
        b.HasIndex(x => x.ManagerUserId);
    }
}

public sealed class UserJobLevelConfiguration : IEntityTypeConfiguration<UserJobLevel>
{
    public void Configure(EntityTypeBuilder<UserJobLevel> b)
    {
        b.ToTable("UserJobLevels", "wf");
        b.HasKey(x => x.UserId);
        b.Property(x => x.UserId).HasMaxLength(WflFieldLimits.UserId);
        b.Property(x => x.UserName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.CreatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.UpdatedBy).HasMaxLength(WflFieldLimits.UserName);
    }
}

public sealed class UserProxyConfiguration : IEntityTypeConfiguration<UserProxy>
{
    public void Configure(EntityTypeBuilder<UserProxy> b)
    {
        b.ToTable("UserProxies", "wf", t => t.HasCheckConstraint("CK_UserProxies_Period", "[EndAtUtc] > [StartAtUtc] AND [PrincipalUserId] <> [ProxyUserId]"));
        b.HasKey(x => x.Id);
        b.Property(x => x.PrincipalUserId).HasMaxLength(WflFieldLimits.UserId).IsRequired();
        b.Property(x => x.PrincipalName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.ProxyUserId).HasMaxLength(WflFieldLimits.UserId).IsRequired();
        b.Property(x => x.ProxyName).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.ScopeModule).HasMaxLength(WflFieldLimits.Module).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.UpdatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.HasIndex(x => new { x.PrincipalUserId, x.IsActive, x.StartAtUtc, x.EndAtUtc })
            .IncludeProperties(x => new { x.ProxyUserId, x.ScopeModule })
            .HasDatabaseName("IX_UserProxies_Lookup");
    }
}

public sealed class ApprovalMatrixRuleConfiguration : IEntityTypeConfiguration<ApprovalMatrixRule>
{
    public void Configure(EntityTypeBuilder<ApprovalMatrixRule> b)
    {
        b.ToTable("ApprovalMatrix", "wf", t => t.HasCheckConstraint("CK_ApprovalMatrix_Range", "[MinAmount] >= 0 AND ([MaxAmount] IS NULL OR [MaxAmount] > [MinAmount])"));
        b.HasKey(x => x.Id);
        b.Property(x => x.BusinessType).HasMaxLength(WflFieldLimits.Module).IsRequired();
        b.Property(x => x.MinAmount).HasPrecision(18, 2);
        b.Property(x => x.MaxAmount).HasPrecision(18, 2);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.Property(x => x.UpdatedBy).HasMaxLength(WflFieldLimits.UserName);
        b.HasIndex(x => new { x.BusinessType, x.OrganizationId, x.MinAmount });
    }
}
