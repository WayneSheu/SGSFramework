using SGSFramework.Core.Abstractions.Entities.AuditLogs;

namespace SGS.Modules.REQ.Infrastructure.Entities;

/// <summary>
/// 需求文件（REQv3）：六大架構維度存於 <see cref="DataJson"/>（Canonical JSON 可重現），條目與澄清題為子表。
/// 跨模組僅保留邏輯鍵（ProjectId、OpportunityId、SourceMeetingId、SourceFileId），不建立實體外鍵。
/// </summary>
public class RequirementDocument : IAuditable
{
    public Guid Id { get; set; }

    /// <summary>REQ-YYYY-NNNN，唯一且不可變。</summary>
    public string DocumentNo { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? CustomerName { get; set; }

    /// <summary>PMS 專案（工單寫入、Scope Creep 開 CR 的目標）。</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>QTN 商機（報價草稿的目標）。</summary>
    public Guid? OpportunityId { get; set; }

    public Guid? SourceMeetingId { get; set; }

    public Guid? SourceFileId { get; set; }

    public string? SourceFileName { get; set; }

    /// <summary>REQv3 結構版本（取代規格的 FormVersionId，確保雜湊可重現）。</summary>
    public string SchemaVersion { get; set; } = "REQv3.0";

    /// <summary>部署模式（由 deployment_env 維度投影，供清單篩選與防呆）。</summary>
    public string? DeploymentMode { get; set; }

    public RequirementDocumentStatus Status { get; set; } = RequirementDocumentStatus.Draft;

    /// <summary>每次儲存草稿遞增。</summary>
    public int CurrentRevision { get; set; } = 1;

    /// <summary>六大維度與摘要（JSON）。</summary>
    public string DataJson { get; set; } = "{}";

    public Guid? ActiveBaselineId { get; set; }

    /// <summary>送審時的內容雜湊（凍結時重算比對，防 TOCTOU 竄改）。</summary>
    public string? SubmittedHash { get; set; }

    public int? SubmittedRevision { get; set; }

    public Guid? SubmittedByUserId { get; set; }

    public DateTimeOffset? SubmittedAtUtc { get; set; }

    /// <summary>走 WFL 時的流程識別碼。</summary>
    public Guid? WorkflowProcessId { get; set; }

    /// <summary>
    /// 送審人指定的會簽人（JSON：{"ProjectManager":"guid",…}）；審查期間這些人可檢視此文件，內建會簽時只有指定者能簽該角色。
    /// </summary>
    public string? ReviewersJson { get; set; }

    public Guid OwnerUserId { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    public List<RequirementItem> Items { get; set; } = [];

    public List<RequirementClarification> Clarifications { get; set; } = [];
}

/// <summary>需求條目（FR／NFR／範疇外／限制）。</summary>
public class RequirementItem : IAuditable
{
    public Guid Id { get; set; }

    public Guid RequirementDocId { get; set; }

    /// <summary>文件內唯一（FR-001、NFR-003…）。</summary>
    public string ItemCode { get; set; } = string.Empty;

    public RequirementCategory Category { get; set; }

    public MoscowPriority MoscowPriority { get; set; } = MoscowPriority.Should;

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>模糊度 1–5；≥ 3 須產生澄清題。</summary>
    public byte AmbiguityScore { get; set; } = 1;

    /// <summary>可回查的來源（seg12、p3、para5…）；AI 條目必填。</summary>
    public string? SourceRef { get; set; }

    public bool IsAiGenerated { get; set; }

    public int SortOrder { get; set; }

    /// <summary>PERT 三點估算（人天），供報價草稿。</summary>
    public decimal? OptimisticDays { get; set; }

    public decimal? MostLikelyDays { get; set; }

    public decimal? PessimisticDays { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    public RequirementDocument? Document { get; set; }
}

/// <summary>蘇格拉底式澄清題（方案 A 嚴格／B 彈性／C 建議 + 預設報價假設）。</summary>
public class RequirementClarification : IAuditable
{
    public Guid Id { get; set; }

    public Guid RequirementDocId { get; set; }

    public Guid? RequirementItemId { get; set; }

    /// <summary>針對的維度（execution_mode…）或 item。</summary>
    public string TargetDimension { get; set; } = string.Empty;

    public string QuestionText { get; set; } = string.Empty;

    /// <summary>{"a":{"title","detail","drawback"},"b":{…},"c":{…}}</summary>
    public string ScenarioOptionsJson { get; set; } = "{}";

    public string DefaultQuoteAssumption { get; set; } = string.Empty;

    /// <summary>a／b／c。</summary>
    public string? SelectedOption { get; set; }

    public string? ClientReply { get; set; }

    public ClarificationStatus ResolutionStatus { get; set; } = ClarificationStatus.Open;

    public bool IsAiGenerated { get; set; }

    public int SortOrder { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    public RequirementDocument? Document { get; set; }
}

/// <summary>
/// 凍結基準（不可變快照）：快照欄位由資料庫 Trigger 禁止 UPDATE，整列禁止 DELETE；
/// 只有向量同步狀態與 PDF 附件識別碼可更新。
/// </summary>
public class RequirementBaseline
{
    public Guid Id { get; set; }

    public Guid RequirementDocId { get; set; }

    public int BaselineVersion { get; set; }

    public int DocumentRevision { get; set; }

    public Guid? WorkflowProcessId { get; set; }

    public string CanonicalPayloadJson { get; set; } = string.Empty;

    public string Sha256Hash { get; set; } = string.Empty;

    /// <summary>簽核軌跡摘要（JSON，凍結當下快照）。</summary>
    public string ApprovalsJson { get; set; } = "[]";

    public string FrozenBy { get; set; } = string.Empty;

    public DateTimeOffset FrozenAtUtc { get; set; }

    public Guid? SupersedesBaselineId { get; set; }

    // ---- 以下為可更新的營運欄位 ----

    public string VectorWorkspace { get; set; } = "contract-sow-baselines";

    public VectorSyncStatus VectorSyncStatus { get; set; } = VectorSyncStatus.Disabled;

    public string? VectorDocId { get; set; }

    public int VectorSyncAttempts { get; set; }

    public string? VectorSyncError { get; set; }

    public Guid? AttachmentPdfFileId { get; set; }
}

/// <summary>內建三方會簽紀錄（未走 WFL 時）。同一內容雜湊每個角色一筆。</summary>
public class RequirementSignoff
{
    public Guid Id { get; set; }

    public Guid RequirementDocId { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public SignoffRole Role { get; set; }

    public SignoffDecision Decision { get; set; }

    public Guid UserId { get; set; }

    public string UserName { get; set; } = string.Empty;

    public string? Comment { get; set; }

    public DateTimeOffset SignedAtUtc { get; set; }
}

/// <summary>需求稽核歷程（Append-Only：Trigger 禁止 UPDATE／DELETE）。</summary>
public class RequirementAuditHistory
{
    public long Id { get; set; }

    public Guid RequirementDocId { get; set; }

    public RequirementAuditAction Action { get; set; }

    public string Actor { get; set; } = string.Empty;

    public string? BeforeHash { get; set; }

    public string? AfterHash { get; set; }

    /// <summary>異動摘要（JSON；不含個資明文或模型原文）。</summary>
    public string? SnapshotDiffJson { get; set; }

    public string? TraceId { get; set; }

    public DateTimeOffset OccurredAtUtc { get; set; }
}

/// <summary>AI 非同步作業（不保存 Prompt 明文，只保存輸入雜湊與結果摘要）。</summary>
public class RequirementAiJob
{
    public Guid Id { get; set; }

    public Guid? RequirementDocId { get; set; }

    public AiJobKind Kind { get; set; }

    public AiJobStatus Status { get; set; } = AiJobStatus.Queued;

    public string InputHash { get; set; } = string.Empty;

    /// <summary>用戶端 Idempotency-Key（同一使用者唯一）。</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>作業參數（非敏感：來源會議／檔案識別碼、選項）。</summary>
    public string ParametersJson { get; set; } = "{}";

    public Guid RequestedByUserId { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public DateTimeOffset RequestedAtUtc { get; set; }

    public DateTimeOffset? StartedAtUtc { get; set; }

    public DateTimeOffset? CompletedAtUtc { get; set; }

    public string? Model { get; set; }

    public string? Error { get; set; }

    public string? ResultSummary { get; set; }

    /// <summary>結果（例如工單拆解計畫、Scope 判讀），JSON。</summary>
    public string? ResultJson { get; set; }
}

/// <summary>視覺化產物（Mermaid、HTML 原型、工單計畫）。</summary>
public class RequirementArtifact : IAuditable
{
    public Guid Id { get; set; }

    public Guid RequirementDocId { get; set; }

    public ArtifactKind Kind { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    public int DocumentRevision { get; set; }

    public bool IsAiGenerated { get; set; }

    public int SelfCorrections { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>範疇蔓延偵測結果。</summary>
public class ScopeCreepFinding : IAuditable
{
    public Guid Id { get; set; }

    public Guid RequirementDocId { get; set; }

    public Guid BaselineId { get; set; }

    public ScopeSourceKind SourceKind { get; set; }

    public string? SourceRef { get; set; }

    public string Excerpt { get; set; } = string.Empty;

    /// <summary>比對到的基準條目代碼（逗號分隔）。</summary>
    public string? MatchedItemCodes { get; set; }

    public ScopeVerdict Verdict { get; set; }

    public byte Confidence { get; set; }

    public string Rationale { get; set; } = string.Empty;

    public ScopeDisposition Disposition { get; set; } = ScopeDisposition.Pending;

    public Guid? ChangeRequestId { get; set; }

    public string? ChangeRequestNo { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>下游推送紀錄（PMS 工單、QTN 報價草稿），經 Outbox 至少一次執行，下游以標記冪等。</summary>
public class RequirementPush
{
    public Guid Id { get; set; }

    public Guid BaselineId { get; set; }

    public PushTarget Target { get; set; }

    /// <summary>PMS ProjectId 或 QTN OpportunityId。</summary>
    public Guid TargetId { get; set; }

    public PushStatus Status { get; set; } = PushStatus.Pending;

    /// <summary>送出的計畫（工單 Epic/Ticket 或報價項目），JSON。</summary>
    public string PayloadJson { get; set; } = "{}";

    public string? ResultJson { get; set; }

    public string? Error { get; set; }

    public int Attempts { get; set; }

    public Guid RequestedByUserId { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public DateTimeOffset RequestedAtUtc { get; set; }

    public DateTimeOffset? CompletedAtUtc { get; set; }
}
