using SGS.Modules.WFL.Infrastructure.Entities;

namespace SGS.Modules.WFL.Application.Contracts;

/// <summary>操作者（由 Controller 依 Claims 與權限建立）</summary>
public sealed record WflActor(string UserId, string Name, bool IsWorkflowAdmin);

public sealed record WflPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

// ---------------- 流程定義 ----------------

public sealed record DefinitionSearchRequest(string? Keyword = null, DefinitionStatus? Status = null, bool LatestOnly = true, int Page = 1, int PageSize = 20);

public sealed record DefinitionSummaryDto(
    Guid Id, string DefinitionKey, int Version, string Name, string? BusinessModule, DefinitionStatus Status,
    string? SubmittedBy, DateTimeOffset? SubmittedAtUtc, string? ReviewedBy, DateTimeOffset? PublishedAtUtc, DateTimeOffset CreatedAtUtc,
    int? PublishedVersion);

public sealed record DefinitionDto(
    Guid Id, string DefinitionKey, int Version, string Name, string? Description, string? BusinessModule, DefinitionStatus Status,
    string DefinitionJson, string? ChangeNote,
    string? SubmittedBy, string? SubmittedById, DateTimeOffset? SubmittedAtUtc,
    string? ReviewedBy, DateTimeOffset? ReviewedAtUtc, string? ReviewComment, DateTimeOffset? PublishedAtUtc,
    string CreatedBy, DateTimeOffset CreatedAtUtc, byte[] RowVersion);

public sealed record SaveDefinitionRequest(string DefinitionKey, string Name, string? Description, string? BusinessModule, string DefinitionJson, string? ChangeNote, byte[]? RowVersion = null);

public sealed record ValidateDefinitionRequest(string DefinitionJson);

public sealed record ValidationResultDto(bool IsValid, IReadOnlyList<string> Errors);

public sealed record ReviewRequest(string? Comment);

// ---------------- 流程實例 / 待辦 ----------------

public sealed record ProcessSearchRequest(
    string? Keyword = null, ProcessStatus? Status = null, string? BusinessModule = null,
    bool MineOnly = true, int Page = 1, int PageSize = 20);

public sealed record ProcessSummaryDto(
    Guid Id, string Title, string BusinessModule, string BusinessKey, string? BusinessUrl, string DefinitionKey, int DefinitionVersion,
    string? InitiatorName, ProcessStatus Status, string? CurrentStepName, DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc,
    int ResubmitCount = 0);

public sealed record TimelineEntryDto(
    DateTimeOffset OccurredAtUtc, string EventType, string? NodeId, string? StepName,
    string? ActorName, string? OnBehalfOfName, string? Comment);

public sealed record StepTaskDto(
    Guid TaskId, int SequenceNo, string AssigneeUserId, string? AssigneeName, string? ProxyName, TaskAction Action,
    string? ActualName, string? Comment, DateTimeOffset? CompletedAtUtc,
    TaskType TaskType = TaskType.Normal, DateTimeOffset? DueAtUtc = null, Guid? ParentTaskId = null, string? TransferredFromName = null);

public sealed record StepDto(
    Guid StepId, int StepOrder, string NodeId, string StepName, SignMode SignMode, StepStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc, IReadOnlyList<StepTaskDto> Tasks);

public sealed record ReturnTargetDto(string NodeId, string StepName);

/// <summary>子流程摘要（流程明細的「子流程」清單）</summary>
public sealed record ChildProcessDto(Guid Id, string DefinitionKey, int DefinitionVersion, string? ParentNodeId, ProcessStatus Status);

public sealed record ProcessDetailDto(
    ProcessSummaryDto Summary, string InitiatorUserId, string? FinalComment, string? DecidedByName,
    IReadOnlyList<StepDto> Steps, IReadOnlyList<TimelineEntryDto> Timeline,
    bool CanWithdraw, Guid? PreviousProcessId = null, int ResubmitCount = 0,
    Guid? ParentProcessId = null, IReadOnlyList<ChildProcessDto>? Children = null);

public sealed record TaskSearchRequest(string? Keyword = null, string? BusinessModule = null, bool IncludeCompleted = false, int Page = 1, int PageSize = 20);

public sealed record TaskSummaryDto(
    Guid TaskId, Guid ProcessId, string Title, string BusinessModule, string BusinessKey, string? BusinessUrl,
    string StepName, SignMode SignMode, string? InitiatorName, string AssigneeUserId, string? AssigneeName, bool IsProxy,
    TaskAction Action, DateTimeOffset CreatedAtUtc, DateTimeOffset? DueAtUtc, DateTimeOffset? CompletedAtUtc,
    bool CanReturn, IReadOnlyList<ReturnTargetDto> ReturnTargets,
    TaskType TaskType = TaskType.Normal, bool CanAddSign = false, bool CanTransfer = false, bool IsOverdue = false, string? TransferredFromName = null);

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum DecisionKind
{
    Approve = 1,
    Reject = 2,
    Return = 3
}

/// <param name="AddSignUserIds">後加簽人員：僅「同意」時可帶，原簽核人同意後，這些人必須全部同意整關才通過</param>
public sealed record DecideRequest(DecisionKind Decision, string? Comment, string? ReturnToNodeId = null, IReadOnlyList<string>? AddSignUserIds = null);

/// <summary>前加簽：原待辦暫停，請這些人先回覆意見，全部回覆後恢復待處理</summary>
public sealed record AddSignRequest(IReadOnlyList<string> UserIds, string? Comment);

/// <summary>轉辦：把待辦改派給另一人</summary>
public sealed record TransferRequest(string ToUserId, string? Comment);

/// <summary>SLA 巡檢結果</summary>
public sealed record SlaPatrolResultDto(int Scanned, int Reminded, int Escalated, int Failed, string Message, int WaitsResumed = 0);

public sealed record DecideResultDto(Guid ProcessId, ProcessStatus ProcessStatus, StepStatus StepStatus, string? CurrentStepName);

public sealed record WithdrawRequest(string? Reason);

// ---------------- 組織簽核設定 ----------------

public sealed record DeptManagerDto(Guid Id, int OrganizationId, string ManagerUserId, string? ManagerName, DateTimeOffset? UpdatedAtUtc);
public sealed record SaveDeptManagerRequest(int OrganizationId, string ManagerUserId);

public sealed record UserJobLevelDto(string UserId, string? UserName, int JobLevel);
public sealed record SaveUserJobLevelRequest(string UserId, int JobLevel);

public sealed record UserProxyDto(
    Guid Id, string PrincipalUserId, string? PrincipalName, string ProxyUserId, string? ProxyName, string ScopeModule,
    DateTimeOffset StartAtUtc, DateTimeOffset EndAtUtc, bool IsActive, string? Reason, bool IsEffectiveNow);
public sealed record SaveUserProxyRequest(string? PrincipalUserId, string ProxyUserId, string? ScopeModule, DateTimeOffset StartAtUtc, DateTimeOffset EndAtUtc, string? Reason, bool IsActive = true);
public sealed record ProxySearchRequest(string? UserId = null, bool EffectiveOnly = false, bool MineOnly = false, int Page = 1, int PageSize = 50);

public sealed record ApprovalMatrixDto(Guid Id, string BusinessType, int? OrganizationId, decimal MinAmount, decimal? MaxAmount, int RequiredJobLevel, string? Description);
public sealed record SaveApprovalMatrixRequest(string BusinessType, int? OrganizationId, decimal MinAmount, decimal? MaxAmount, int RequiredJobLevel, string? Description);

/// <summary>簽核人預覽（設計流程時檢查策略能否解析出人）</summary>
public sealed record ResolvePreviewRequest(string InitiatorUserId, string NodeJson, Dictionary<string, object?>? Variables = null, string? BusinessModule = null);
public sealed record ResolvedApproverDto(string UserId, string? Name, string? ProxyUserId, string? ProxyName);
public sealed record ResolvePreviewDto(IReadOnlyList<ResolvedApproverDto> Approvers, IReadOnlyList<string> Warnings);

// ---------- M4：流程績效報表 ----------

/// <summary>報表查詢條件：期間以「流程起單時間」篩選（最長 366 天），未指定時預設最近 30 天</summary>
public sealed record WorkflowReportRequest(DateTimeOffset? From = null, DateTimeOffset? To = null, string? BusinessModule = null, string? DefinitionKey = null);

public sealed record ReportSummaryDto(
    int ProcessTotal, int Running, int Approved, int Rejected, int Withdrawn,
    double AvgCycleHours, double P90CycleHours, double ReturnRate, double ResubmitRate, double OverdueRate,
    int PendingTasks, int OverduePendingTasks);

public sealed record ReportStepStatDto(
    string DefinitionKey, string NodeId, string StepName, int Count,
    double AvgHours, double P90Hours, double ReturnRate, double RejectRate, double OverdueRate);

public sealed record ReportAssigneeStatDto(
    string UserId, string? Name, int Handled, double AvgHours, double P90Hours, double OverdueRate, int PendingCount);

public sealed record WorkflowReportDto(
    DateTimeOffset From, DateTimeOffset To, ReportSummaryDto Summary,
    IReadOnlyList<ReportStepStatDto> Steps, IReadOnlyList<ReportAssigneeStatDto> Assignees);

// ---------------- M5-4：版本差異、流程變數、在途單改派 ----------------

public sealed record DefinitionDiffItemDto(string Kind, string NodeId, string? NodeName, IReadOnlyList<string> Changes);

public sealed record DefinitionDiffDto(string DefinitionKey, int FromVersion, int ToVersion, IReadOnlyList<DefinitionDiffItemDto> Items);

public sealed record ProcessVariableDto(string Name, string Value, bool Masked);

public sealed record ReassignRequest(string FromUserId, string ToUserId, string? Reason = null);

public sealed record ReassignResultDto(int Matched, int Reassigned, IReadOnlyList<string> Skipped);
