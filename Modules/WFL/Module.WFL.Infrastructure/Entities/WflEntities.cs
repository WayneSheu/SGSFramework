using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGS.Modules.WFL.Infrastructure.Entities;

/// <summary>流程定義版本生命週期（Maker-Checker）：Draft → PendingApproval → Published → Archived；駁回回到 Rejected。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("wf.definition", "流程定義狀態")]
public enum DefinitionStatus : byte
{
    [Display(Name = "草稿")]
    [StatusTone(StatusTones.Neutral)]
    Draft = 0,
    [Display(Name = "待審核")]
    [StatusTone(StatusTones.Warning)]
    PendingApproval = 1,
    [Display(Name = "已發佈")]
    [StatusTone(StatusTones.Success)]
    Published = 2,
    [Display(Name = "已封存")]
    [StatusTone(StatusTones.Neutral)]
    Archived = 3,
    [Display(Name = "已駁回")]
    [StatusTone(StatusTones.Danger)]
    Rejected = 4,
}

/// <summary>流程實例狀態（與 Core WorkflowProcessState 數值一致）</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("wf.process", "流程實例狀態")]
public enum ProcessStatus : byte
{
    [Display(Name = "簽核中")]
    [StatusTone(StatusTones.Warning)]
    Running = 1,
    [Display(Name = "已核准")]
    [StatusTone(StatusTones.Success)]
    Approved = 2,
    [Display(Name = "已駁回")]
    [StatusTone(StatusTones.Danger)]
    Rejected = 3,
    [Display(Name = "已抽單")]
    [StatusTone(StatusTones.Neutral)]
    Withdrawn = 4,
}

/// <summary>關卡狀態</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("wf.step", "簽核關卡狀態")]
public enum StepStatus : byte
{
    [Display(Name = "簽核中")]
    [StatusTone(StatusTones.Warning)]
    Pending = 1,
    [Display(Name = "已通過")]
    [StatusTone(StatusTones.Success)]
    Approved = 2,
    [Display(Name = "已駁回")]
    [StatusTone(StatusTones.Danger)]
    Rejected = 3,
    [Display(Name = "已退回")]
    [StatusTone(StatusTones.Danger)]
    Returned = 4,
    [Display(Name = "已作廢")]
    [StatusTone(StatusTones.Neutral)]
    Cancelled = 5,
}

/// <summary>會簽模式</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SignMode : byte
{
    /// <summary>單人簽核（多位候選人時任一人簽即可，等同 Or）</summary>
    Single = 1,
    /// <summary>並行會簽：全部同意才通過，任一駁回即駁回</summary>
    ParallelAnd = 2,
    /// <summary>或簽：任一人同意即通過</summary>
    Or = 3,
    /// <summary>順序會簽：依序逐一簽核</summary>
    Sequential = 4,
}

/// <summary>待辦類型</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TaskType : byte
{
    Normal = 1,
    /// <summary>前加簽：供意見，不參與整關計算；回覆後原待辦恢復待處理</summary>
    PreSign = 2,

    /// <summary>後加簽：原簽核人同意後加人續簽，須全部同意整關才通過</summary>
    PostSign = 3,

    /// <summary>逾時升級：上層主管的替代待辦，決議後結果複製到父待辦</summary>
    Escalation = 4,
}

/// <summary>待辦處理結果</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("wf.task", "簽核待辦狀態")]
public enum TaskAction : byte
{
    [Display(Name = "待處理")]
    [StatusTone(StatusTones.Warning)]
    Pending = 0,
    [Display(Name = "同意")]
    [StatusTone(StatusTones.Success)]
    Approved = 1,
    [Display(Name = "駁回")]
    [StatusTone(StatusTones.Danger)]
    Rejected = 2,
    [Display(Name = "退回")]
    [StatusTone(StatusTones.Danger)]
    Returned = 3,
    [Display(Name = "等待前加簽")]
    [StatusTone(StatusTones.Info)]
    WaitingPreSign = 4,
    [Display(Name = "系統取消")]
    [StatusTone(StatusTones.Neutral)]
    Cancelled = 5,
    /// <summary>順序會簽尚未輪到（不出現在待辦匣）</summary>
    [Display(Name = "尚未輪到")]
    [StatusTone(StatusTones.Neutral)]
    Queued = 6,
}

/// <summary>流程定義（每個版本一列；DefinitionJson 為自建 DSL，見 Application WorkflowModel）</summary>
[DisplayName("流程定義")]
public class WorkflowDefinition : IAuditable
{
    public Guid Id { get; set; }

    /// <summary>定義鍵，例如 dfm.version.approval</summary>
    public string DefinitionKey { get; set; } = string.Empty;

    public int Version { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>適用模組代碼（顯示與篩選用）</summary>
    public string? BusinessModule { get; set; }

    public DefinitionStatus Status { get; set; } = DefinitionStatus.Draft;

    public string DefinitionJson { get; set; } = "{}";

    public string? ChangeNote { get; set; }

    public string? SubmittedById { get; set; }
    public string? SubmittedBy { get; set; }
    public DateTimeOffset? SubmittedAtUtc { get; set; }
    public string? ReviewedById { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public string? ReviewComment { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>流程實例主表（待辦、時間軸與併發控制的唯一真實來源）</summary>
[DisplayName("流程實例")]
public class WorkflowProcess
{
    public Guid Id { get; set; }
    public Guid DefinitionId { get; set; }
    public string DefinitionKey { get; set; } = string.Empty;
    public int DefinitionVersion { get; set; }
    public string BusinessModule { get; set; } = string.Empty;
    public string BusinessKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? BusinessUrl { get; set; }
    public string InitiatorUserId { get; set; } = string.Empty;
    public string? InitiatorName { get; set; }
    public ProcessStatus Status { get; set; } = ProcessStatus.Running;

    /// <summary>目前等待中的節點（書籤）</summary>
    public string? CurrentNodeId { get; set; }

    /// <summary>停在計時等待節點（Wait）時的到期時間；到期後由排程巡檢續行（其餘時間為 null）</summary>
    public DateTimeOffset? WaitUntilUtc { get; set; }

    public string VariablesJson { get; set; } = "{}";

    /// <summary>已建立的關卡數（下一關 StepOrder = StepCount + 1）</summary>
    public int StepCount { get; set; }

    public string? FinalComment { get; set; }
    public string? DecidedByUserId { get; set; }
    public string? DecidedByName { get; set; }

    /// <summary>同一業務單前一次（已抽單或駁回）的流程；重送時自動串聯</summary>
    public Guid? PreviousProcessId { get; set; }

    /// <summary>第幾次重送（首次起單為 0）</summary>
    public int ResubmitCount { get; set; }

    /// <summary>子流程：發起它的父流程（一般流程為 null）</summary>
    public Guid? ParentProcessId { get; set; }

    /// <summary>子流程：父流程中的 SubProcess 節點代碼</summary>
    public string? ParentNodeId { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>簽核關卡（退回重審時以新的 StepOrder 建立新列，保留歷史）</summary>
[DisplayName("簽核關卡")]
public class ApprovalStep
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public int StepOrder { get; set; }
    public string NodeId { get; set; } = string.Empty;
    public string StepName { get; set; } = string.Empty;

    /// <summary>平行分支：此關卡所屬分支的起始節點代碼（非平行分支內為 null）</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(100)]
    public string? BranchNodeId { get; set; }

    public SignMode SignMode { get; set; } = SignMode.Single;
    public StepStatus Status { get; set; } = StepStatus.Pending;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>個人待辦（含代理人）</summary>
[DisplayName("簽核待辦")]
public class ApprovalTask
{
    public Guid Id { get; set; }
    public Guid StepId { get; set; }
    public Guid ProcessId { get; set; }
    public Guid? ParentTaskId { get; set; }
    public TaskType TaskType { get; set; } = TaskType.Normal;
    public int SequenceNo { get; set; } = 1;

    /// <summary>應簽核人</summary>
    public string AssigneeUserId { get; set; } = string.Empty;
    public string? AssigneeName { get; set; }

    /// <summary>建立待辦時解析出的有效代理人（可代為簽核）</summary>
    public string? ProxyUserId { get; set; }
    public string? ProxyName { get; set; }

    public TaskAction Action { get; set; } = TaskAction.Pending;

    /// <summary>實際操作人（本人或代理人）</summary>
    public string? ActualUserId { get; set; }
    public string? ActualName { get; set; }

    public string? Comment { get; set; }
    public DateTimeOffset? DueAtUtc { get; set; }

    /// <summary>下次提醒時間（null＝不再提醒）；巡檢只比對此欄位</summary>
    public DateTimeOffset? NextRemindAtUtc { get; set; }

    /// <summary>升級時間（null＝不升級）</summary>
    public DateTimeOffset? EscalateAtUtc { get; set; }

    public int RemindCount { get; set; }
    public DateTimeOffset? LastRemindedAtUtc { get; set; }
    public DateTimeOffset? EscalatedAtUtc { get; set; }

    /// <summary>轉辦前的原簽核人</summary>
    public string? TransferredFromUserId { get; set; }
    public string? TransferredFromName { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
}

/// <summary>流程時間軸事件</summary>
[DisplayName("流程時間軸")]
public class WorkflowTimelineEntry
{
    public long Id { get; set; }
    public Guid ProcessId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }

    /// <summary>Started / StepCreated / Approved / Rejected / Returned / StepApproved / StepRejected / Completed / Withdrawn / Warning</summary>
    public string EventType { get; set; } = string.Empty;

    public string? NodeId { get; set; }
    public string? StepName { get; set; }
    public string? ActorUserId { get; set; }
    public string? ActorName { get; set; }
    public string? OnBehalfOfUserId { get; set; }
    public string? OnBehalfOfName { get; set; }
    public string? Comment { get; set; }
}

/// <summary>部門主管對照（org.Organization.Id → 主管 UserId）；ORG 模組未提供主管欄位，由工作流自管</summary>
[DisplayName("部門主管")]
public class DeptManager : IAuditable
{
    public Guid Id { get; set; }
    public int OrganizationId { get; set; }
    public string ManagerUserId { get; set; } = string.Empty;
    public string? ManagerName { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>人員職級（核決矩陣比對用；數字越大職級越高）</summary>
[DisplayName("人員職級")]
public class UserJobLevel : IAuditable
{
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public int JobLevel { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>職務代理期間</summary>
[DisplayName("職務代理")]
public class UserProxy : IAuditable
{
    public Guid Id { get; set; }
    public string PrincipalUserId { get; set; } = string.Empty;
    public string? PrincipalName { get; set; }
    public string ProxyUserId { get; set; } = string.Empty;
    public string? ProxyName { get; set; }

    /// <summary>代理範圍：ALL 或模組代碼（例如 DFM）</summary>
    public string ScopeModule { get; set; } = "ALL";

    public DateTimeOffset StartAtUtc { get; set; }
    public DateTimeOffset EndAtUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Reason { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>核決權限矩陣：依單據類型、部門、金額區間決定最低核決職級</summary>
[DisplayName("核決矩陣")]
public class ApprovalMatrixRule : IAuditable
{
    public Guid Id { get; set; }
    public string BusinessType { get; set; } = string.Empty;

    /// <summary>適用部門；null 表全公司</summary>
    public int? OrganizationId { get; set; }

    public decimal MinAmount { get; set; }

    /// <summary>金額上限（不含）；null 表無上限</summary>
    public decimal? MaxAmount { get; set; }

    public int RequiredJobLevel { get; set; }
    public string? Description { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}
