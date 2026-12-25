using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGS.Modules.REQ.Infrastructure.Entities;

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("req.document", "需求文件狀態")]
public enum RequirementDocumentStatus
{
    [Display(Name = "草稿", Description = "可編輯；可執行 AI 萃取。")]
    [StatusTone(StatusTones.Neutral)]
    Draft = 0,

    [Display(Name = "AI 解析中", Description = "AI 正在萃取需求，完成前不可編輯。")]
    [StatusTone(StatusTones.Info)]
    AiDrafting = 1,

    [Display(Name = "審查中", Description = "已送三方會簽，內容鎖定。")]
    [StatusTone(StatusTones.Warning)]
    InReview = 2,

    [Display(Name = "已凍結", Description = "已建立不可變基準（SHA-256）。")]
    [StatusTone(StatusTones.Success)]
    Frozen = 3,

    [Display(Name = "已取代", Description = "已有新版本基準。")]
    [StatusTone(StatusTones.Neutral)]
    Superseded = 4,

    [Display(Name = "已作廢", Description = "文件已作廢。")]
    [StatusTone(StatusTones.Danger)]
    Cancelled = 5
}

/// <summary>需求條目分類。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RequirementCategory
{
    FR = 0,
    NFR = 1,
    OutOfScope = 2,
    Constraint = 3
}

/// <summary>MoSCoW 優先級。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MoscowPriority
{
    Must = 0,
    Should = 1,
    Could = 2,
    Wont = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("req.clarification", "澄清題狀態")]
public enum ClarificationStatus
{
    [Display(Name = "待回覆", Description = "等待客戶選擇方案或回覆。")]
    [StatusTone(StatusTones.Warning)]
    Open = 0,

    [Display(Name = "已回覆", Description = "客戶已選擇方案或回覆。")]
    [StatusTone(StatusTones.Success)]
    Answered = 1,

    [Display(Name = "以預設假設接受", Description = "客戶未回覆，以預設報價假設鎖定報價邊界。")]
    [StatusTone(StatusTones.Info)]
    AcceptedAsAssumption = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("req.vectorSync", "向量庫同步狀態")]
public enum VectorSyncStatus
{
    [Display(Name = "未啟用", Description = "向量庫介接未啟用。")]
    [StatusTone(StatusTones.Neutral)]
    Disabled = 0,

    [Display(Name = "待同步", Description = "等待背景作業同步至向量庫。")]
    [StatusTone(StatusTones.Info)]
    Pending = 1,

    [Display(Name = "已同步", Description = "已同步至向量庫。")]
    [StatusTone(StatusTones.Success)]
    Synced = 2,

    [Display(Name = "同步失敗", Description = "重試仍失敗，可由管理頁重送。")]
    [StatusTone(StatusTones.Danger)]
    Failed = 3
}

/// <summary>三方會簽角色。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SignoffRole
{
    ProjectManager = 0,
    Architect = 1,
    Engineering = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SignoffDecision
{
    Approve = 0,
    Reject = 1
}

/// <summary>稽核動作（Append-Only）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RequirementAuditAction
{
    Create = 0,
    AiDraft = 1,
    SaveDraft = 2,
    SubmitReview = 3,
    Signoff = 4,
    Reject = 5,
    Withdraw = 6,
    Freeze = 7,
    VerifyHash = 8,
    Reopen = 9,
    CrAmend = 10,
    TicketPush = 11,
    QuotePush = 12,
    Cancel = 13,
    Export = 14,
    Artifact = 15
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AiJobKind
{
    Extraction = 0,
    Clarification = 1,
    Diagram = 2,
    Prototype = 3,
    SelfCorrect = 4,
    TicketBreakdown = 5,
    ScopeCheck = 6
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("req.aiJob", "AI 作業狀態")]
public enum AiJobStatus
{
    [Display(Name = "排隊中", Description = "等待算力。")]
    [StatusTone(StatusTones.Neutral)]
    Queued = 0,

    [Display(Name = "執行中", Description = "模型推論中。")]
    [StatusTone(StatusTones.Info)]
    Running = 1,

    [Display(Name = "完成", Description = "AI 結果已寫入。")]
    [StatusTone(StatusTones.Success)]
    Succeeded = 2,

    [Display(Name = "失敗", Description = "作業失敗。")]
    [StatusTone(StatusTones.Danger)]
    Failed = 3,

    [Display(Name = "降級人工", Description = "模型不可用或輸出無法解析，請人工填寫。")]
    [StatusTone(StatusTones.Warning)]
    Fallback = 4
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArtifactKind
{
    Mermaid = 0,
    HtmlPrototype = 1,
    TicketPlan = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScopeSourceKind
{
    Text = 0,
    Meeting = 1,
    Ticket = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScopeVerdict
{
    WithinScope = 0,
    OutOfScope = 1,
    NewRequirement = 2,
    Unclear = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("req.scopeFinding", "範疇偵測處置")]
public enum ScopeDisposition
{
    [Display(Name = "待處理", Description = "待 PM 判斷。")]
    [StatusTone(StatusTones.Warning)]
    Pending = 0,

    [Display(Name = "已忽略", Description = "判定為範疇內或不處理。")]
    [StatusTone(StatusTones.Neutral)]
    Ignored = 1,

    [Display(Name = "已開立 CR", Description = "已開立需求變更單。")]
    [StatusTone(StatusTones.Success)]
    CrCreated = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PushTarget
{
    PmsTasks = 0,
    QtnQuote = 1,

    /// <summary>基準變更開立的 PMS 需求變更單（同步建立，不經 Outbox）。</summary>
    PmsChangeRequest = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("req.push", "下游推送狀態")]
public enum PushStatus
{
    [Display(Name = "待推送", Description = "等待背景作業推送。")]
    [StatusTone(StatusTones.Info)]
    Pending = 0,

    [Display(Name = "成功", Description = "已全部寫入下游模組。")]
    [StatusTone(StatusTones.Success)]
    Succeeded = 1,

    [Display(Name = "部分成功", Description = "部分項目或依賴失敗。")]
    [StatusTone(StatusTones.Warning)]
    Partial = 2,

    [Display(Name = "失敗", Description = "推送失敗。")]
    [StatusTone(StatusTones.Danger)]
    Failed = 3
}
