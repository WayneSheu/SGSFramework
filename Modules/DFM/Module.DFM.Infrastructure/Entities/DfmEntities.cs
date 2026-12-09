using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using SGSFramework.Core.Abstractions.Statuses;

namespace SGS.Modules.DFM.Infrastructure.Entities;

/// <summary>表單版本生命週期：Draft → PendingApproval → Published → Archived；駁回回到 Rejected（可再編修後重送）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("dfm.version", "表單版本狀態")]
public enum FormVersionStatus : byte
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

/// <summary>填寫紀錄狀態。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
[StatusEnum("dfm.submission", "表單填寫狀態")]
public enum SubmissionStatus : byte
{
    [Display(Name = "草稿")]
    [StatusTone(StatusTones.Neutral)]
    Draft = 0,
    [Display(Name = "已送出")]
    [StatusTone(StatusTones.Success)]
    Submitted = 1,
    [Display(Name = "已作廢")]
    [StatusTone(StatusTones.Danger)]
    Voided = 2,
}

/// <summary>表單主檔：代碼、名稱、存取角色與單號規則；內容以版本（FormVersion）管理。</summary>
[DisplayName("動態表單")]
[Comment("動態表單主檔")]
public class FormDefinition : IAuditable
{
    public Guid Id { get; set; }

    [Comment("表單代碼（唯一）")]
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    [Comment("分類代碼")]
    public string? CategoryCode { get; set; }

    [Comment("可填寫角色（逗號分隔；空白代表具 DFM.SUBMISSION.FILL 者皆可）")]
    public string? AllowedRoles { get; set; }

    public bool IsEnabled { get; set; } = true;

    [Comment("目前生效（已發佈）版本")]
    public Guid? PublishedVersionId { get; set; }

    public int? PublishedVersionNumber { get; set; }

    [Comment("已使用的最大版本號")]
    public int LatestVersionNumber { get; set; }

    [Comment("單號前綴（R-09）")]
    public string DocNoPrefix { get; set; } = string.Empty;

    [Comment("單號日期格式，例如 yyyyMMdd；空白代表不含日期")]
    public string? DocNoDateFormat { get; set; } = "yyyyMMdd";

    [Comment("單號流水號位數")]
    public int DocNoSeqDigits { get; set; } = 4;

    [Timestamp]
    public byte[] RowVersion { get; set; } = [];

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>表單版本：BuilderJson（設計器原始模型）＋ SchemaJson（發佈時由伺服器重新編譯）。已發佈版本不可修改。</summary>
[DisplayName("動態表單版本")]
[Comment("動態表單版本（不可變快照）")]
public class FormVersion : IAuditable
{
    public Guid Id { get; set; }
    public Guid FormDefinitionId { get; set; }
    public int VersionNumber { get; set; }
    public FormVersionStatus Status { get; set; } = FormVersionStatus.Draft;

    [Comment("設計器模型 JSON（無損二次編輯）")]
    public string BuilderJson { get; set; } = "{}";

    [Comment("執行期 Schema JSON（送審時由伺服器編譯）")]
    public string? SchemaJson { get; set; }

    [Comment("SchemaJson 的 SHA-256")]
    public string? SchemaHash { get; set; }

    [Comment("版本說明")]
    public string? ChangeNote { get; set; }

    public string? SubmittedBy { get; set; }

    [Comment("送審者使用者 Id（職責分離以 Id 比對；舊資料為 null 時退回以名稱比對）")]
    public string? SubmittedById { get; set; }

    public DateTimeOffset? SubmittedAtUtc { get; set; }
    public string? ReviewedBy { get; set; }

    [Comment("審核者使用者 Id")]
    public string? ReviewedById { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public string? ReviewComment { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = [];

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>填寫紀錄：鎖定填寫當下的版本（FormVersionId），資料以 JSON 保存。</summary>
[DisplayName("動態表單填寫紀錄")]
[Comment("動態表單填寫紀錄")]
public class FormSubmission : IAuditable
{
    public Guid Id { get; set; }
    public Guid FormDefinitionId { get; set; }
    public Guid FormVersionId { get; set; }

    [Comment("表單代碼（冗餘，便於查詢）")]
    public string FormCode { get; set; } = string.Empty;

    public int VersionNumber { get; set; }

    [Comment("單號（送出時產生）")]
    public string? DocumentNo { get; set; }

    public SubmissionStatus Status { get; set; } = SubmissionStatus.Draft;

    [Comment("表單資料 JSON（含 *_label 選項快照）")]
    [AuditIgnore] // 表單內容可能含個資：不複製進稽核日誌；內容軌跡由 FormSubmissionHistory 負責
    public string DataJson { get; set; } = "{}";

    [Comment("填寫人使用者 Id")]
    public string OwnerId { get; set; } = string.Empty;

    public string OwnerName { get; set; } = string.Empty;

    public DateTimeOffset? SubmittedAtUtc { get; set; }

    public string? VoidReason { get; set; }
    public string? VoidedBy { get; set; }
    public DateTimeOffset? VoidedAtUtc { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = [];

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>填寫紀錄異動軌跡（R-06）：每次存草稿 / 送出 / 作廢的前後內容。本身即為紀錄，不再經 AuditInterceptor。</summary>
[Comment("動態表單填寫異動軌跡")]
public class FormSubmissionHistory
{
    public long Id { get; set; }
    public Guid SubmissionId { get; set; }

    [Comment("Create / SaveDraft / Submit / Void")]
    public string Action { get; set; } = string.Empty;

    public string Actor { get; set; } = string.Empty;
    public DateTimeOffset AtUtc { get; set; }

    [Comment("異動前資料 JSON")]
    public string? BeforeJson { get; set; }

    [Comment("異動後資料 JSON")]
    public string? AfterJson { get; set; }

    [Comment("異動欄位清單（逗號分隔）")]
    public string? ChangedFields { get; set; }

    public string? Note { get; set; }
}

/// <summary>提升欄位索引（Promoted Fields）：表單中標記 Indexed 的欄位值，供填寫紀錄篩選。</summary>
[Comment("動態表單查詢索引")]
public class FormSubmissionIndex
{
    public long Id { get; set; }
    public Guid SubmissionId { get; set; }
    public Guid FormDefinitionId { get; set; }
    public string FieldKey { get; set; } = string.Empty;
    public string? StringValue { get; set; }
    public decimal? NumberValue { get; set; }
    public DateTime? DateValue { get; set; }
}

/// <summary>
/// 填寫紀錄引用的 FMS 檔案（附件 / 簽名）。FileId 唯一：同一檔案只能屬於一筆填寫紀錄，
/// 防止以他人檔案 Id 掛到自己的紀錄後取得下載權。
/// </summary>
[Comment("動態表單填寫附件")]
public class FormSubmissionFile
{
    public long Id { get; set; }
    public Guid SubmissionId { get; set; }
    public Guid FileId { get; set; }
    public string FieldKey { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>單號流水號（每張表單、每個日期區間一列）。</summary>
[Comment("動態表單單號流水號")]
public class FormDocumentSequence
{
    public Guid FormDefinitionId { get; set; }

    [Comment("期間鍵（依日期格式產生；不含日期時為 ALL）")]
    public string Period { get; set; } = string.Empty;

    public int LastValue { get; set; }
}

/// <summary>
/// 報告版型（M5）：管理者上傳的 Excel（.xlsx）範本，內含 <c>{{欄位}}</c> 佔位符；匯出單筆填寫紀錄時填入資料。
/// 範本檔以位元組存於資料庫（上限 2 MB，僅版面、不含個資），不依賴選用的 FMS 模組。綁表單、不綁版本。
/// </summary>
[DisplayName("動態表單報告版型")]
[Comment("動態表單 Excel 報告版型")]
public class FormReportTemplate : IAuditable
{
    public Guid Id { get; set; }
    public Guid FormDefinitionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    [AuditIgnore] // 檔案位元組不複製進稽核日誌
    public byte[] Content { get; set; } = [];
    public bool IsEnabled { get; set; } = true;
    /// <summary>該表單的預設版型（匯出未指定版型時使用）；同一表單至多一個。</summary>
    public bool IsDefault { get; set; }
    /// <summary>目前版本號（從 1 起算）；內容（<see cref="Content"/>）即此版本，被取代的舊版本存於 <see cref="FormReportTemplateVersion"/>。</summary>
    public int VersionNumber { get; set; } = 1;
    /// <summary>目前版本自何時起生效（用於重現「某筆紀錄送出當時」的版型）。</summary>
    public DateTimeOffset VersionEffectiveFromUtc { get; set; }
    /// <summary>目前版本的說明與建立者（封存為歷史版本時一併保留）。</summary>
    public string? VersionNote { get; set; }
    public string? VersionCreatedBy { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>報告版型的歷史版本（被新版本取代後封存，內容不可變）；用於重現舊紀錄當時的報告版面。</summary>
[DisplayName("動態表單報告版型歷史版本")]
[Comment("動態表單報告版型歷史版本")]
public class FormReportTemplateVersion : IAuditable
{
    public Guid Id { get; set; }
    public Guid TemplateId { get; set; }
    public int VersionNumber { get; set; }
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    [AuditIgnore]
    public byte[] Content { get; set; } = [];
    /// <summary>版本說明（上傳新版本時填寫；還原時自動註記來源）。</summary>
    public string? Note { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset SupersededAtUtc { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>表單範本（R-17）：以範本快速建立新表單。</summary>
[DisplayName("動態表單範本")]
[Comment("動態表單範本")]
public class FormTemplate : IAuditable
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? CategoryCode { get; set; }
    public string BuilderJson { get; set; } = "{}";
    public bool IsEnabled { get; set; } = true;

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>
/// 下拉選單代碼清單（資料來源 dfm.lookup）：管理者維護、可階層（ParentValue）以支援級聯下拉，
/// 例如縣市 → 行政區；無須寫程式即可新增選項來源。
/// </summary>
[DisplayName("動態表單選項清單")]
[Comment("動態表單下拉選項清單")]
public class FormLookupItem : IAuditable
{
    public Guid Id { get; set; }

    [Comment("清單代碼")]
    public string ListCode { get; set; } = string.Empty;

    [Comment("上層選項值（級聯用；null 代表第一層）")]
    public string? ParentValue { get; set; }

    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsEnabled { get; set; } = true;

    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}
