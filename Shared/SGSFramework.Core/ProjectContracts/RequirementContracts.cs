namespace SGSFramework.Core.ProjectContracts;

// =====================================================================================
// AI 需求分析（SGS.Modules.REQ）的跨模組 Core 契約。外掛之間不可互相參考，一律經由這些介面：
//   MTG 提供逐字稿（IMeetingTranscriptSource）、PMS 接收工單與 CR（IRequirementTaskWriteback／IChangeRequestIntake）、
//   QTN 接收報價草稿（IRequirementQuoteDraft）。對方模組未安裝時由 Null 實作接管並回報 503。
// =====================================================================================

/// <summary>跨模組呼叫的通用結果：<see cref="StatusCode"/> 沿用 HTTP 語意（400 驗證、403、404、409、503 模組未安裝）。</summary>
public sealed record IntegrationResult<T>(T? Value, string? Error, int StatusCode = 200)
{
    public bool Succeeded => Error is null;

    public static IntegrationResult<T> Success(T value) => new(value, null);

    public static IntegrationResult<T> Failure(string error, int statusCode = 400) => new(default, error, statusCode);
}

// ---------------------------------- MTG：逐字稿 ----------------------------------

/// <summary>會議摘要（選擇來源會議用）。</summary>
public sealed record MeetingSourceSummary(Guid MeetingId, string Title, DateTimeOffset MeetingTimeUtc, Guid? ProjectId, int SegmentCount, bool HasMinutes);

/// <summary>逐字稿一行：<see cref="Ref"/> 為可回查的來源位置（<c>seg{序號}</c>），需求條目的 SourceRef 以此引用。</summary>
public sealed record MeetingTranscriptLine(string Ref, string? Speaker, double? StartSeconds, string Text);

/// <summary>會議逐字稿（已套用校正文字）；<see cref="MinutesMarkdown"/> 為最新版紀要（可能為 null）。</summary>
public sealed record MeetingTranscript(
    Guid MeetingId,
    string Title,
    DateTimeOffset MeetingTimeUtc,
    Guid? ProjectId,
    IReadOnlyList<MeetingTranscriptLine> Lines,
    string? MinutesMarkdown);

/// <summary>
/// 會議逐字稿來源（Core 契約）：由 SGS.Modules.MTG 實作，必須套用 MTG 的會議可見性（關聯專案而看不到者當作不存在，防 IDOR）。
/// </summary>
public interface IMeetingTranscriptSource
{
    bool IsAvailable { get; }

    Task<IReadOnlyList<MeetingSourceSummary>> SearchAsync(Guid userId, bool viewAll, string? keyword, int max, CancellationToken cancellationToken = default);

    Task<IntegrationResult<MeetingTranscript>> GetAsync(Guid userId, bool viewAll, Guid meetingId, CancellationToken cancellationToken = default);
}

public sealed class NullMeetingTranscriptSource : IMeetingTranscriptSource
{
    public bool IsAvailable => false;

    public Task<IReadOnlyList<MeetingSourceSummary>> SearchAsync(Guid userId, bool viewAll, string? keyword, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MeetingSourceSummary>>([]);

    public Task<IntegrationResult<MeetingTranscript>> GetAsync(Guid userId, bool viewAll, Guid meetingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(IntegrationResult<MeetingTranscript>.Failure("會議助理模組（MTG）未安裝，無法讀取逐字稿。", 503));
}

// ---------------------------------- PMS：工單雙層迴圈 ----------------------------------

/// <summary>工單（Ticket）：<see cref="TempId"/> 為 REQ 端暫時識別碼（如 T-01），<see cref="BlockedByTempIds"/> 為前置依賴。</summary>
public sealed record RequirementTicketItem(
    string TempId,
    string Title,
    string? Description,
    string Track,
    int StoryPoints,
    IReadOnlyList<string> BlockedByTempIds,
    IReadOnlyList<string> RequirementItemCodes);

/// <summary>Epic 與其所屬工單。</summary>
public sealed record RequirementEpicItem(string TempId, string Title, string? Description, IReadOnlyList<RequirementTicketItem> Tickets);

/// <summary>
/// 凍結基準 → 專案 WBS 工單的請求。<see cref="BaselineId"/> 與每個 TempId 組成冪等標記，重送不會重複建立。
/// </summary>
public sealed record RequirementTaskRequest(
    Guid ProjectId,
    Guid BaselineId,
    string DocumentNo,
    int BaselineVersion,
    string BaselineSha256,
    DateOnly StartDate,
    Guid UserId,
    string Actor,
    IReadOnlyList<RequirementEpicItem> Epics);

/// <summary>單一 TempId 的寫入結果（Epic 與 Ticket 皆有一筆）。</summary>
public sealed record RequirementTaskResult(string TempId, Guid? TaskId, bool AlreadyExisted, string? Error)
{
    public bool Succeeded => TaskId is not null;
}

/// <summary>整批寫入結果：<see cref="Tasks"/> 依 Epic → Ticket 順序；<see cref="DependencyErrors"/> 為無法建立的依賴線說明。</summary>
public sealed record RequirementTaskBatchResult(IReadOnlyList<RequirementTaskResult> Tasks, int DependenciesCreated, IReadOnlyList<string> DependencyErrors);

/// <summary>
/// 凍結基準 → 專案 WBS（Core 契約）：由 SGS.Modules.PMS 實作「雙層迴圈」寫入：外層建 Epic 取得真實 Id，
/// 內層建 Ticket 並維護 TempId → 真實 TaskId 對照，最後依 <see cref="RequirementTicketItem.BlockedByTempIds"/> 建立前後置依賴。
/// 必須沿用 PMS 甘特圖權限（PM／Tech Lead、專案進行中、非成員 404）。
/// </summary>
public interface IRequirementTaskWriteback
{
    bool IsAvailable { get; }

    Task<IntegrationResult<RequirementTaskBatchResult>> WriteAsync(RequirementTaskRequest request, CancellationToken cancellationToken = default);
}

public sealed class NullRequirementTaskWriteback : IRequirementTaskWriteback
{
    public bool IsAvailable => false;

    public Task<IntegrationResult<RequirementTaskBatchResult>> WriteAsync(RequirementTaskRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(IntegrationResult<RequirementTaskBatchResult>.Failure("專案管理模組（PMS）未安裝，無法寫入工單。", 503));
}

// ---------------------------------- QTN：報價草稿 ----------------------------------

/// <summary>報價 WBS 項目（PERT 三點估算，人天）。<see cref="Phase"/> 為 QTN WbsPhase 名稱（無法對應時由 QTN 歸入預設階段）。</summary>
public sealed record RequirementQuoteItem(
    string Key,
    string? ParentKey,
    string Name,
    string? Deliverable,
    string? Phase,
    decimal OptimisticDays,
    decimal MostLikelyDays,
    decimal PessimisticDays,
    string? RequirementItemCode);

/// <summary>
/// 凍結基準 → 報價草稿的請求。<see cref="BaselineId"/> 為冪等鍵：同一基準在同一商機只會建立一份草稿。
/// <see cref="Assumptions"/> 為各澄清題的預設報價假設（DefaultQuoteAssumption），寫入報價備註鎖定報價邊界。
/// </summary>
public sealed record RequirementQuoteRequest(
    Guid OpportunityId,
    Guid BaselineId,
    string DocumentNo,
    int BaselineVersion,
    string BaselineSha256,
    string Title,
    Guid UserId,
    string Actor,
    IReadOnlyList<RequirementQuoteItem> Items,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> OutOfScope);

public sealed record RequirementQuoteResult(Guid QuoteVersionId, string QuoteNo, bool AlreadyExisted);

/// <summary>
/// 凍結基準 → 報價草稿（Core 契約）：由 SGS.Modules.QTN 實作；只建立草稿、不送審，沿用 QTN 商機權限（商機業務）。
/// </summary>
public interface IRequirementQuoteDraft
{
    bool IsAvailable { get; }

    Task<IntegrationResult<RequirementQuoteResult>> CreateDraftAsync(RequirementQuoteRequest request, CancellationToken cancellationToken = default);
}

public sealed class NullRequirementQuoteDraft : IRequirementQuoteDraft
{
    public bool IsAvailable => false;

    public Task<IntegrationResult<RequirementQuoteResult>> CreateDraftAsync(RequirementQuoteRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(IntegrationResult<RequirementQuoteResult>.Failure("報價管理模組（QTN）未安裝，無法建立報價草稿。", 503));
}

// ---------------------------------- PMS：Scope Creep → CR ----------------------------------

/// <summary>
/// 範疇蔓延 → 需求變更單（FORM-CR-01）。<see cref="FindingId"/> 為冪等鍵；<see cref="Description"/> 須引用凍結基準條款與 SHA-256。
/// </summary>
public sealed record ChangeRequestIntakeRequest(
    Guid ProjectId,
    Guid FindingId,
    string Title,
    string Description,
    bool CustomerInitiated,
    Guid UserId,
    string Actor);

public sealed record ChangeRequestIntakeResult(Guid ChangeRequestId, string CrNo, bool AlreadyExisted);

/// <summary>需求變更單建立（Core 契約）：由 SGS.Modules.PMS 實作，沿用 CR 建立規則（僅專案 PM、專案進行中）。</summary>
public interface IChangeRequestIntake
{
    bool IsAvailable { get; }

    Task<IntegrationResult<ChangeRequestIntakeResult>> CreateAsync(ChangeRequestIntakeRequest request, CancellationToken cancellationToken = default);
}

public sealed class NullChangeRequestIntake : IChangeRequestIntake
{
    public bool IsAvailable => false;

    public Task<IntegrationResult<ChangeRequestIntakeResult>> CreateAsync(ChangeRequestIntakeRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(IntegrationResult<ChangeRequestIntakeResult>.Failure("專案管理模組（PMS）未安裝，無法建立需求變更單。", 503));
}
