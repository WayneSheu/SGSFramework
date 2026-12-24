using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Contracts;

// ============================== 結果與錯誤 ==============================

/// <summary>REQ 錯誤（控制器轉為 RFC 9457 ProblemDetails，附 code 與 traceId）。</summary>
public sealed record ReqError(string Code, int Status, string Title, string Detail)
{
    public static ReqError Validation(string detail, string code = "REQ.VALIDATION_FAILED") => new(code, 400, "Invalid Request", detail);
    public static ReqError NotFound(string detail = "資源不存在。") => new("REQ.NOT_FOUND", 404, "Resource Not Found", detail);
    public static ReqError Forbidden(string detail, string code = "REQ.FORBIDDEN") => new(code, 403, "Forbidden", detail);
    public static ReqError Conflict(string code, string detail) => new(code, 409, "Conflict", detail);
    public static ReqError Unprocessable(string code, string detail) => new(code, 422, "Unprocessable Entity", detail);
    public static ReqError Unavailable(string detail, string code = "REQ.DEPENDENCY_UNAVAILABLE") => new(code, 503, "Service Unavailable", detail);
    public static ReqError Concurrency() => new("REQ.CONCURRENCY_CONFLICT", 409, "Conflict", "資料已被其他人修改，請重新載入後再試。");
}

public sealed class ReqResult<T>
{
    private ReqResult(T? value, ReqError? error) { Value = value; Error = error; }

    public T? Value { get; }
    public ReqError? Error { get; }
    public bool IsSuccess => Error is null;

    public static ReqResult<T> Success(T value) => new(value, null);
    public static ReqResult<T> Failure(ReqError error) => new(default, error);

    public static implicit operator ReqResult<T>(ReqError error) => Failure(error);
}

public sealed record PagedList<T>(IReadOnlyList<T> Items, int PageNumber, int PageSize, int TotalCount);

/// <summary>呼叫者身分（由控制器自 Claims 建立）。</summary>
/// <param name="LabId">已驗證的目前實驗室，供 AI 用量歸屬。</param>
public sealed record ReqCaller(Guid UserId, string Name, bool ViewAllProjects, string? TraceId, string? LabId = null);

// ============================== 文件 ==============================

public sealed record DocumentSearchRequest
{
    public string? Keyword { get; init; }
    public RequirementDocumentStatus? Status { get; init; }
    public Guid? ProjectId { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed record DocumentListDto(
    Guid Id, string DocumentNo, string Title, string? CustomerName, RequirementDocumentStatus Status, int CurrentRevision,
    string? DeploymentMode, Guid? ProjectId, int ItemCount, int OpenClarifications, Guid? ActiveBaselineId,
    string CreatedBy, DateTimeOffset CreatedAtUtc, DateTimeOffset? UpdatedAtUtc);

public sealed record CreateDocumentRequest(string Title, string? CustomerName, Guid? ProjectId, Guid? OpportunityId, Guid? SourceMeetingId);

/// <summary>儲存草稿（整份六維度與摘要；RowVersion 為 Base64）。</summary>
public sealed record UpdateDocumentRequest(
    string RowVersion, string Title, string? CustomerName, Guid? ProjectId, Guid? OpportunityId,
    RequirementDimensions Dimensions, string? Summary);

public sealed record ItemDto(
    Guid Id, string ItemCode, RequirementCategory Category, MoscowPriority MoscowPriority, string Title, string Description,
    byte AmbiguityScore, string? SourceRef, bool IsAiGenerated, int SortOrder,
    decimal? OptimisticDays, decimal? MostLikelyDays, decimal? PessimisticDays, bool Edited);

public sealed record ScenarioOption(string Title, string Detail, string? Risk);

public sealed record ScenarioOptions(ScenarioOption A, ScenarioOption B, ScenarioOption C);

public sealed record ClarificationDto(
    Guid Id, Guid? RequirementItemId, string? ItemCode, string TargetDimension, string QuestionText, ScenarioOptions Options,
    string DefaultQuoteAssumption, string? SelectedOption, string? ClientReply, ClarificationStatus ResolutionStatus, bool IsAiGenerated, int SortOrder);

public sealed record GuardFindingDto(string Code, string Severity, string Message);

public sealed record DocumentDto(
    Guid Id, string DocumentNo, string Title, string? CustomerName, Guid? ProjectId, Guid? OpportunityId,
    Guid? SourceMeetingId, Guid? SourceFileId, string? SourceFileName, string SchemaVersion, string? DeploymentMode,
    RequirementDocumentStatus Status, int CurrentRevision, RequirementDimensions Dimensions, string? Summary,
    Guid? ActiveBaselineId, string? SubmittedHash, Guid? WorkflowProcessId, bool InWorkflow,
    IReadOnlyList<ItemDto> Items, IReadOnlyList<ClarificationDto> Clarifications, IReadOnlyList<GuardFindingDto> GuardFindings,
    IReadOnlyList<string> SubmitBlockers, string RowVersion, string CreatedBy, DateTimeOffset CreatedAtUtc, string? UpdatedBy, DateTimeOffset? UpdatedAtUtc);

// ============================== 條目與澄清題 ==============================

public sealed record ItemInput(
    RequirementCategory Category, MoscowPriority MoscowPriority, string Title, string Description, byte AmbiguityScore,
    string? SourceRef, decimal? OptimisticDays = null, decimal? MostLikelyDays = null, decimal? PessimisticDays = null, int? SortOrder = null);

public sealed record ClarificationInput(
    Guid? RequirementItemId, string TargetDimension, string QuestionText, ScenarioOptions Options, string DefaultQuoteAssumption);

/// <summary>回覆澄清題：選擇方案（a／b／c）及／或文字回覆；<see cref="AcceptAssumption"/> 表示客戶未回覆、以預設報價假設接受。</summary>
public sealed record AnswerClarificationRequest(string? SelectedOption, string? ClientReply, bool AcceptAssumption = false, byte? NewAmbiguityScore = null);

// ============================== AI 作業 ==============================

/// <summary>AI 萃取來源：會議（MTG 逐字稿）或已上傳檔案（FMS）擇一；<see cref="Text"/> 為直接貼上的文字。</summary>
public sealed record ExtractionRequest(Guid? MeetingId, Guid? FileId, string? Text, bool ReplaceAiItems = true);

public sealed record AiJobDto(
    Guid Id, Guid? RequirementDocId, AiJobKind Kind, AiJobStatus Status, string RequestedBy, DateTimeOffset RequestedAtUtc,
    DateTimeOffset? StartedAtUtc, DateTimeOffset? CompletedAtUtc, string? Model, string? Error, string? ResultSummary,
    Guid? ResultId = null);

public sealed record UploadedSourceDto(Guid FileId, string FileName, long FileSize, string Sha256);

public sealed record MeetingSourceDto(Guid MeetingId, string Title, DateTimeOffset MeetingTimeUtc, Guid? ProjectId, int SegmentCount, bool HasMinutes);

// ============================== 稽核 ==============================

public sealed record AuditHistoryDto(long Id, RequirementAuditAction Action, string Actor, string? BeforeHash, string? AfterHash, string? Detail, DateTimeOffset OccurredAtUtc);

/// <summary>維度目錄（前端選項）。</summary>
public sealed record DimensionCatalogDto(string Key, string Label, bool MultiSelect, IReadOnlyList<DimensionCatalog.Option> Options);

// ============================== 審查、會簽與基準 ==============================

/// <summary>
/// 送審：<see cref="RowVersion"/> 確保送出的是使用者看到的版本；三位會簽人（PM／架構師／研發代表）由送審人指定，
/// 走工作流程時必填，內建會簽時選填（未指定則任何具凍結權限者可簽該角色）。
/// </summary>
public sealed record SubmitReviewRequest(string RowVersion, Guid? ProjectManagerUserId, Guid? ArchitectUserId, Guid? EngineeringUserId);

/// <summary>內建會簽：<see cref="ContentHash"/> 為簽核人畫面上看到的送審雜湊（與目前內容不符即拒簽）。</summary>
public sealed record SignoffRequest(SignoffRole Role, SignoffDecision Decision, string ContentHash, string? Comment);

public sealed record WithdrawRequest(string? Reason);

public sealed record SignoffDto(SignoffRole Role, SignoffDecision Decision, string UserName, string? Comment, DateTimeOffset SignedAtUtc, string ContentHash);

public sealed record ReviewStatusDto(
    Guid DocumentId, RequirementDocumentStatus Status, string? SubmittedHash, string? CurrentHash, bool HashMatches,
    Guid? WorkflowProcessId, IReadOnlyDictionary<string, Guid> Reviewers, IReadOnlyList<SignoffDto> Signoffs, IReadOnlyList<SignoffRole> PendingRoles);

public sealed record BaselineListDto(
    Guid Id, Guid RequirementDocId, int BaselineVersion, int DocumentRevision, string Sha256Hash, string FrozenBy, DateTimeOffset FrozenAtUtc,
    Guid? SupersedesBaselineId, bool IsActive, VectorSyncStatus VectorSyncStatus, Guid? AttachmentPdfFileId);

public sealed record BaselineDto(BaselineListDto Header, string DocumentNo, string Title, string CanonicalPayloadJson, string ApprovalsJson);

/// <summary>驗章結果：重算凍結內容的 SHA-256 與保存的雜湊比對。</summary>
public sealed record VerifyResultDto(Guid BaselineId, bool Valid, string StoredHash, string ComputedHash, bool CanonicalFormValid, DateTimeOffset VerifiedAtUtc);

/// <summary>凍結時記錄的會簽人（寫入 ApprovalsJson）。</summary>
public sealed record BaselineApproval(string Role, string UserId, string UserName, string? Comment, DateTimeOffset? DecidedAtUtc, string Channel);

// ============================== 圖表與原型 ==============================

/// <summary>產生產出物：Kind 為 Mermaid 或 HtmlPrototype；DiagramType 為 flowchart／sequenceDiagram／erDiagram／useCaseDiagram（以 flowchart LR 呈現）。</summary>
public sealed record GenerateArtifactRequest(ArtifactKind Kind, string? DiagramType);

/// <summary>前端 mermaid.parse 的錯誤訊息。</summary>
public sealed record SelfCorrectRequest(string ParseError);

public sealed record UpdateArtifactRequest(string Title, string Content);

public sealed record ArtifactListDto(
    Guid Id, ArtifactKind Kind, string Title, int DocumentRevision, bool IsAiGenerated, int SelfCorrections,
    string CreatedBy, DateTimeOffset CreatedAtUtc, DateTimeOffset? UpdatedAtUtc);

/// <summary>Csp 只在 HTML 原型提供：前端 iframe 的 csp 屬性與 sandbox 一起使用。</summary>
public sealed record ArtifactDto(
    Guid Id, Guid RequirementDocId, ArtifactKind Kind, string Title, string Content, int DocumentRevision, bool IsAiGenerated, int SelfCorrections,
    string? Csp, string CreatedBy, DateTimeOffset CreatedAtUtc, string? UpdatedBy, DateTimeOffset? UpdatedAtUtc);

// ============================== 下游整合（M5） ==============================

public sealed record TicketPlanDto(Guid ArtifactId, Guid BaselineId, TicketPlan Plan, IReadOnlyList<PlanIssue> Issues, int TotalStoryPoints, DateTimeOffset UpdatedAtUtc);

public sealed record UpdateTicketPlanRequest(TicketPlan Plan);

/// <summary>推送工單至 PMS 專案：ProjectId 未填時用需求文件關聯的專案。</summary>
public sealed record PushTicketsRequest(Guid ArtifactId, Guid? ProjectId, DateOnly StartDate);

/// <summary>建立 QTN 報價草稿：OpportunityId 未填時用需求文件關聯的商機。</summary>
public sealed record PushQuoteRequest(Guid? OpportunityId);

public sealed record PushDto(
    Guid Id, Guid BaselineId, PushTarget Target, Guid TargetId, PushStatus Status, int Attempts, string? Error, string? ResultSummary,
    string RequestedBy, DateTimeOffset RequestedAtUtc, DateTimeOffset? CompletedAtUtc, string? TargetName = null,
    Guid? ResultId = null);

/// <summary>
/// 生效基準與「最近一次推送到該專案的其他版本」之差異。<see cref="FromBaselineId"/> 為 null 表示首次推送，不需要變更單。
/// </summary>
public sealed record BaselineChangeDto(
    Guid? ProjectId, Guid? FromBaselineId, int? FromVersion, Guid ToBaselineId, int ToVersion,
    BaselineDiff Diff, IReadOnlyList<AffectedTicketDto> AffectedTickets, BaselineChangeRequestDto? ChangeRequest,
    bool CanPush, string? BlockReason);

/// <summary>已刪除或移出範圍的條目，在 PMS 既有的工單。</summary>
public sealed record AffectedTicketDto(Guid TaskId, string Title, IReadOnlyList<string> ItemCodes);

public sealed record BaselineChangeRequestDto(Guid Id, string CrNo, ChangeRequestOutcome? Outcome, string StatusName);

/// <summary>由基準差異開立變更單；CustomerInitiated 為 true 時建為客戶 CR，否則為內部 CR。</summary>
public sealed record OpenBaselineChangeRequest(Guid? ProjectId, bool CustomerInitiated);

/// <summary>關聯選項搜尋（PMS 專案、QTN 商機共用）。</summary>
public sealed record LinkOptionSearchRequest(string? Keyword);

/// <summary>可關聯的 PMS 專案或 QTN 商機；<see cref="Note"/> 為補充說明（客戶、是否已有報價）。</summary>
public sealed record LinkOptionDto(Guid Id, string Code, string Name, string? Note = null);

/// <summary>需求文件目前的關聯；看不到的專案或商機為 null。<see cref="CrProject"/> 為範疇蔓延開 CR 時會使用的專案。</summary>
public sealed record DocumentLinksDto(LinkOptionDto? Project, LinkOptionDto? Opportunity, Guid? CrProjectId, LinkOptionDto? CrProject);

/// <summary>範疇偵測：來源為貼上文字或 MTG 會議逐字稿（二擇一）。</summary>
public sealed record ScopeCheckRequest(string? Text, Guid? MeetingId);

public sealed record ScopeCheckResultDto(Guid BaselineId, int BlocksChecked, int Findings, bool Truncated, IReadOnlyList<ScopeFindingDto> Items);

public sealed record ScopeFindingDto(
    Guid Id, Guid RequirementDocId, Guid BaselineId, ScopeSourceKind SourceKind, string? SourceRef, string Excerpt,
    IReadOnlyList<string> MatchedItemCodes, ScopeVerdict Verdict, byte Confidence, string Rationale,
    ScopeDisposition Disposition, Guid? ChangeRequestId, string? ChangeRequestNo, string CreatedBy, DateTimeOffset CreatedAtUtc);

public sealed record DisposeFindingRequest(string? Reason);

public sealed record VectorSyncDto(Guid BaselineId, VectorSyncStatus Status, int Attempts, string? Error, string? VectorDocId);
