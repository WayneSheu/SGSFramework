using System.Text.Json.Serialization;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGS.Modules.PMS.Infrastructure.Entities;

/// <summary>問題單類型（SOP 6 分流）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TicketType
{
    /// <summary>操作諮詢：PM 直接回覆並補入 FAQ。</summary>
    Consultation = 0,

    /// <summary>需求變更：走 CR 流程（SOP 第 4 章）。</summary>
    ChangeRequest = 1,

    /// <summary>系統異常：依 P1／P2／P3 分級。</summary>
    Incident = 2,

    /// <summary>資料撈取：視合約計費。</summary>
    DataRequest = 3
}

/// <summary>異常優先級（SOP 6.3）。僅「系統異常」需要。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TicketPriority
{
    P1 = 1,
    P2 = 2,
    P3 = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("pms.ticket", "工單狀態")]
public enum TicketStatus
{
    /// <summary>已受理，待 PM 分流。</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "已受理", Description = "已受理，待 PM 分流。")]
    [StatusTone(StatusTones.Info)]
    Received = 0,

    /// <summary>處理中。</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "處理中", Description = "處理中。")]
    [StatusTone(StatusTones.Info)]
    InProgress = 1,

    /// <summary>修復者已回報，待非作者驗證。</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "待驗證", Description = "修復者已回報，待非作者驗證。")]
    [StatusTone(StatusTones.Warning)]
    PendingVerify = 2,

    /// <summary>驗證通過，待客戶複測與 PM 結案。</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "待複測", Description = "驗證通過，待客戶複測與 PM 結案。")]
    [StatusTone(StatusTones.Warning)]
    PendingRetest = 3,

    [System.ComponentModel.DataAnnotations.Display(Name = "已結案")]
    [StatusTone(StatusTones.Neutral)]
    Closed = 4,

    [System.ComponentModel.DataAnnotations.Display(Name = "已取消")]
    [StatusTone(StatusTones.Neutral)]
    Cancelled = 5
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TicketSource
{
    Manual = 0,
    Line = 1,
    Email = 2,
    Stakeholder = 3
}

/// <summary>SLA 燈號（SOP 附錄 B-3）。以查詢當下時間動態計算，不持久化。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("pms.sla", "SLA 狀態")]
public enum SlaStatus
{
    /// <summary>不適用：CR（待報價確認）或尚未分流。</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "不適用", Description = "不適用：CR（待報價確認）或尚未分流。")]
    [StatusTone(StatusTones.Neutral)]
    NotApplicable = 0,

    [System.ComponentModel.DataAnnotations.Display(Name = "計時中")]
    [StatusTone(StatusTones.Info)]
    InProgress = 1,

    /// <summary>距到期不足 2 小時。</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "即將逾時", Description = "距到期不足 2 小時。")]
    [StatusTone(StatusTones.Warning)]
    DueSoon = 2,

    [System.ComponentModel.DataAnnotations.Display(Name = "已逾時")]
    [StatusTone(StatusTones.Danger)]
    Overdue = 3,

    [System.ComponentModel.DataAnnotations.Display(Name = "如期達成")]
    [StatusTone(StatusTones.Success)]
    MetOnTime = 4,

    [System.ComponentModel.DataAnnotations.Display(Name = "逾時達成")]
    [StatusTone(StatusTones.Warning)]
    MetLate = 5
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TicketEventType
{
    Created = 0,
    Triaged = 1,
    Assigned = 2,
    Resolved = 3,
    Verified = 4,
    VerificationFailed = 5,
    Closed = 6,
    Cancelled = 7,
    Reopened = 8,
    AttachmentAdded = 9,
    Comment = 10
}
