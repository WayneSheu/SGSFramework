using System.Text.Json.Nodes;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Contracts;

/// <summary>分頁結果。</summary>
public sealed record DfmPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

/// <summary>目前操作者（由 Controller 依 Claims 與權限建立）。</summary>
public sealed record DfmActor(
    string UserId,
    string UserName,
    IReadOnlySet<string> Roles,
    bool CanReadAllSubmissions = false,
    bool CanVoidSubmissions = false)
{
    public static DfmActor System { get; } = new("SYSTEM", "System", new HashSet<string>());
}

// ================= 表單主檔 =================

public sealed record FormDefinitionDto(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    string? CategoryCode,
    string? AllowedRoles,
    bool IsEnabled,
    Guid? PublishedVersionId,
    int? PublishedVersionNumber,
    int LatestVersionNumber,
    FormVersionStatus? OpenVersionStatus,
    Guid? OpenVersionId,
    string DocNoPrefix,
    string? DocNoDateFormat,
    int DocNoSeqDigits,
    string CreatedBy,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

public sealed record FormSearchRequest
{
    public string? Keyword { get; init; }
    public string? CategoryCode { get; init; }
    public bool? IsEnabled { get; init; }
    /// <summary>只列出已發佈且可由目前使用者填寫的表單（填寫入口使用）。</summary>
    public bool FillableOnly { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed record CreateFormRequest
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? CategoryCode { get; init; }
    public string? AllowedRoles { get; init; }
    public string? DocNoPrefix { get; init; }
    public string? DocNoDateFormat { get; init; } = "yyyyMMdd";
    public int DocNoSeqDigits { get; init; } = 4;
    /// <summary>以範本建立（R-17）。</summary>
    public Guid? TemplateId { get; init; }
}

public sealed record UpdateFormRequest
{
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? CategoryCode { get; init; }
    public string? AllowedRoles { get; init; }
    public string DocNoPrefix { get; init; } = string.Empty;
    public string? DocNoDateFormat { get; init; }
    public int DocNoSeqDigits { get; init; } = 4;
}

public sealed record SetEnabledRequest(bool IsEnabled);

// ================= 版本 =================

public sealed record FormVersionSummaryDto(
    Guid Id,
    Guid FormDefinitionId,
    string FormCode,
    string FormName,
    int VersionNumber,
    FormVersionStatus Status,
    string? ChangeNote,
    string? SubmittedBy,
    DateTimeOffset? SubmittedAtUtc,
    string? ReviewedBy,
    DateTimeOffset? ReviewedAtUtc,
    string? ReviewComment,
    DateTimeOffset? PublishedAtUtc,
    string CreatedBy,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

public sealed record FormVersionDto(FormVersionSummaryDto Summary, FormBuilderModel Builder, FormSchema? Schema, string? SchemaHash, string? RowVersion = null);

public sealed record SaveDraftRequest
{
    public FormBuilderModel Builder { get; init; } = new();
    public string? ChangeNote { get; init; }
    /// <summary>目前編輯的版本權杖（選用）；帶了且與資料庫不符代表他人已修改，回 409 避免互相覆寫。</summary>
    public string? RowVersion { get; init; }
}

public sealed record CompileResultDto(bool Success, IReadOnlyList<FormCompileError> Errors, FormSchema? Schema);

public sealed record SubmitVersionRequest(string? ChangeNote);

public sealed record ReviewRequest(string? Comment);

public sealed record VersionSearchRequest
{
    public FormVersionStatus? Status { get; init; }
    public Guid? FormDefinitionId { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

// ================= 填寫紀錄 =================

public sealed record NewSubmissionDto(
    Guid FormDefinitionId,
    string FormCode,
    string FormName,
    Guid FormVersionId,
    int VersionNumber,
    FormSchema Schema,
    JsonObject Data);

public sealed record SubmissionDto(
    Guid Id,
    Guid FormDefinitionId,
    string FormCode,
    string FormName,
    Guid FormVersionId,
    int VersionNumber,
    string? DocumentNo,
    SubmissionStatus Status,
    string OwnerId,
    string OwnerName,
    DateTimeOffset? SubmittedAtUtc,
    string? VoidReason,
    string? VoidedBy,
    DateTimeOffset? VoidedAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    string RowVersion,
    bool CanEdit,
    FormSchema Schema,
    JsonObject Data,
    IReadOnlyList<DfmUploadedFileDto>? Files = null);

public sealed record SubmissionListItemDto(
    Guid Id,
    Guid FormDefinitionId,
    string FormCode,
    string FormName,
    int VersionNumber,
    string? DocumentNo,
    SubmissionStatus Status,
    string OwnerName,
    DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>提升欄位篩選：Operator 為 eq / contains / gte / lte。</summary>
public sealed record IndexFilter(string FieldKey, string Operator, string Value);

public sealed record SubmissionSearchRequest
{
    public Guid? FormDefinitionId { get; init; }
    public SubmissionStatus? Status { get; init; }
    /// <summary>單號或填寫人關鍵字。</summary>
    public string? Keyword { get; init; }
    /// <summary>只看自己的紀錄（不具 READ_ALL 時強制為 true）。</summary>
    public bool MineOnly { get; init; }
    public DateTimeOffset? SubmittedFrom { get; init; }
    public DateTimeOffset? SubmittedTo { get; init; }
    public List<IndexFilter> Filters { get; init; } = [];
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed record SaveSubmissionRequest
{
    public Guid FormVersionId { get; init; }
    public JsonObject Data { get; init; } = [];
    /// <summary>更新既有草稿時帶入（Base64），用於樂觀並行控制。</summary>
    public string? RowVersion { get; init; }
}

public sealed record VoidSubmissionRequest(string Reason, string? RowVersion = null);

public sealed record SubmissionHistoryDto(long Id, string Action, string Actor, DateTimeOffset AtUtc, string? ChangedFields, string? Note);

/// <summary>前端預檢（不寫入）：回傳重算後資料、欄位狀態與錯誤（含非同步規則與資料來源檢查）。</summary>
/// <summary>上傳完成的檔案（FileId 填入附件 / 簽名欄位）。</summary>
public sealed record DfmUploadedFileDto(Guid FileId, string FileName, long Size, string ContentType);

public sealed record PrecheckResultDto(JsonObject Data, IReadOnlyDictionary<string, List<string>> Errors);

// ================= 資料來源 / 選項清單 / 範本 =================

public sealed record DataSourceInfoDto(string Code, string Name, string? Description, IReadOnlyList<string> ParameterNames, bool SupportsCascade);

public sealed record AsyncFunctionInfoDto(string Name, string? Description);

public sealed record DataSourceOptionsRequest
{
    public Dictionary<string, string>? Parameters { get; init; }
    /// <summary>級聯父欄位值（依 DependsOn 順序）。</summary>
    public List<string?>? ParentValues { get; init; }
    public string? Search { get; init; }
    /// <summary>填寫中的表單版本。帶入時伺服器只回應該版本 Schema 實際宣告的資料來源（並採用宣告的參數）；未帶入僅限具設計權限者（預覽）。</summary>
    public Guid? FormVersionId { get; init; }
}

public sealed record LookupListDto(string ListCode, int ItemCount, int EnabledCount);

public sealed record LookupItemDto(Guid Id, string ListCode, string? ParentValue, string Value, string Label, int SortOrder, bool IsEnabled);

public sealed record LookupItemInput
{
    public string ListCode { get; init; } = string.Empty;
    public string? ParentValue { get; init; }
    public string Value { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsEnabled { get; init; } = true;
}

public sealed record TemplateSummaryDto(Guid Id, string Name, string? Description, string? CategoryCode, bool IsEnabled, DateTimeOffset CreatedAtUtc);

public sealed record TemplateDto(TemplateSummaryDto Summary, FormBuilderModel Builder);

public sealed record TemplateInput
{
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? CategoryCode { get; init; }
    public bool IsEnabled { get; init; } = true;
    public FormBuilderModel Builder { get; init; } = new();
}

public sealed record CreateTemplateFromVersionRequest(Guid VersionId, string Name, string? Description);

/// <summary>報告版型摘要（不含檔案內容）。<c>Warnings</c> 為佔位符與目前發佈版 Schema 的比對提示。</summary>
public sealed record ReportTemplateDto(
    Guid Id,
    Guid FormDefinitionId,
    string Name,
    string FileName,
    long SizeBytes,
    bool IsEnabled,
    bool IsDefault,
    IReadOnlyList<string> Placeholders,
    IReadOnlyList<string> Warnings,
    DateTimeOffset? UpdatedAtUtc,
    int VersionNumber = 1);

public sealed record ReportTemplateUpdateRequest(string? Name, bool? IsEnabled, bool? IsDefault);

/// <summary>可在範本中使用的佔位符對照（由發佈版 Schema 產生）。</summary>
public sealed record ReportPlaceholderDto(string Token, string Label, string Kind);

/// <summary>匯出時可選用的報告版型（僅名稱，不含檔案內容與佔位符）。</summary>
public sealed record ReportTemplateOptionDto(Guid Id, string Name, bool IsDefault, int VersionNumber = 1, IReadOnlyList<ReportTemplateVersionOptionDto>? Versions = null);

/// <summary>匯出時可選的版本（含目前版本）。</summary>
public sealed record ReportTemplateVersionOptionDto(int VersionNumber, DateTimeOffset EffectiveFromUtc, string? Note);

/// <summary>報告版型的版本歷程列（含目前版本）。</summary>
public sealed record ReportTemplateVersionDto(
    int VersionNumber,
    string FileName,
    long SizeBytes,
    string? Note,
    DateTimeOffset EffectiveFromUtc,
    DateTimeOffset? SupersededAtUtc,
    bool IsCurrent,
    string CreatedBy);

/// <summary>匯出報告時的版型選擇：未指定版本時用最新版；<c>AsOfSubmission</c> 為重現紀錄送出當時生效的版本。</summary>
public sealed record ReportSelection(Guid? TemplateId = null, int? Version = null, bool AsOfSubmission = false);
