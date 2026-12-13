namespace SGSFramework.Core.Workflows;

/// <summary>流程實例最終結果</summary>
public enum WorkflowOutcome
{
    /// <summary>核准結案</summary>
    Approved = 1,

    /// <summary>駁回結案</summary>
    Rejected = 2,

    /// <summary>申請人抽單或系統取消</summary>
    Withdrawn = 3
}

/// <summary>流程實例狀態（對應 wf.WorkflowProcess.Status）</summary>
public enum WorkflowProcessState
{
    /// <summary>不存在或工作流模組未安裝</summary>
    None = 0,
    Running = 1,
    Approved = 2,
    Rejected = 3,
    Withdrawn = 4
}

/// <summary>
/// 起單請求。<see cref="BusinessModule"/> + <see cref="BusinessKey"/> 唯一識別一張業務單，
/// 同一張單同時只能有一個進行中的流程。
/// </summary>
public sealed record WorkflowStartRequest
{
    /// <summary>流程定義鍵，例如 dfm.version.approval；以目前已發佈版本起單</summary>
    public required string DefinitionKey { get; init; }

    /// <summary>來源模組代碼，例如 DFM；完成時依此找回 <see cref="IWorkflowCompletionHandler"/></summary>
    public required string BusinessModule { get; init; }

    /// <summary>業務單號（上限 64 字）</summary>
    public required string BusinessKey { get; init; }

    /// <summary>顯示用標題，例如「表單 REQ v3 發佈核准」（上限 200 字）</summary>
    public required string Title { get; init; }

    /// <summary>申請人 UserId（ApplicationUser.Id）</summary>
    public required string InitiatorUserId { get; init; }

    /// <summary>申請人顯示名稱</summary>
    public string? InitiatorName { get; init; }

    /// <summary>業務單站內連結（以 / 開頭），待辦清單點擊時導向</summary>
    public string? BusinessUrl { get; init; }

    /// <summary>流程變數：條件節點與核決矩陣使用，例如 amount、businessType</summary>
    public IReadOnlyDictionary<string, object?> Variables { get; init; } = new Dictionary<string, object?>();
}

/// <param name="Started">是否成功起單</param>
/// <param name="ProcessId">流程實例識別碼</param>
/// <param name="Error">失敗原因（例如未發佈定義、已有進行中流程、解析不到簽核人）</param>
public sealed record WorkflowStartResult(bool Started, Guid? ProcessId, string? Error)
{
    /// <summary>工作流模組未安裝：呼叫端應退回原本的審批邏輯</summary>
    public static readonly WorkflowStartResult NotAvailable = new(false, null, "工作流程模組未安裝");

    public static WorkflowStartResult Ok(Guid processId) => new(true, processId, null);
    public static WorkflowStartResult Fail(string error) => new(false, null, error);
}

/// <summary>簽核關卡結果</summary>
public enum WorkflowStepResult
{
    Approved = 1,
    Rejected = 2,
    Returned = 3
}

/// <summary>
/// 結案事件中的單一簽核關卡結果（依關卡順序）：讓來源模組把每一關的決議寫回自己的稽核紀錄，
/// 並能依「最後被駁回的關卡」決定業務語意（例如 PM 駁回＝退回修改、高階主管駁回＝否決）。
/// </summary>
/// <param name="NodeId">流程定義中的節點代碼</param>
/// <param name="DecidedByUserId">實際決議人（本人或代理人）</param>
public sealed record WorkflowStepOutcome(
    string NodeId,
    string StepName,
    int StepOrder,
    WorkflowStepResult Result,
    string? DecidedByUserId,
    string? DecidedByName,
    string? Comment,
    DateTimeOffset? DecidedAtUtc);

/// <summary>流程結案事件：由工作流模組於交易提交後經 Outbox 冪等投遞給來源模組</summary>
public sealed record WorkflowCompletedEvent(
    Guid ProcessId,
    string BusinessModule,
    string BusinessKey,
    WorkflowOutcome Outcome,
    string? DecidedByUserId,
    string? DecidedByName,
    string? FinalComment,
    DateTimeOffset CompletedAtUtc,
    IReadOnlyList<WorkflowStepOutcome>? Steps = null);

/// <summary>
/// 工作流起單（Core 契約）：由 SGS.Modules.WFL 外掛實作。未安裝時由 <see cref="NullWorkflowLauncher"/> 接管，
/// <see cref="IsAvailable"/> 為 false，呼叫端應維持原本的審批邏輯。
/// </summary>
public interface IWorkflowLauncher
{
    /// <summary>工作流模組是否已安裝且可起單</summary>
    bool IsAvailable { get; }

    /// <summary>指定定義鍵是否已有發佈版本</summary>
    Task<bool> HasPublishedDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default);

    Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default);

    /// <summary>抽單 / 取消進行中流程（不觸發完成處理器的 Approved / Rejected 邏輯，只投遞 Withdrawn）</summary>
    Task<bool> WithdrawAsync(string businessModule, string businessKey, string byUserId, string? reason, CancellationToken cancellationToken = default);

    /// <summary>查詢業務單最近一筆流程狀態</summary>
    Task<WorkflowProcessState> GetStateAsync(string businessModule, string businessKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// 來源模組實作的流程結案處理器（以 DI 註冊多個，依 <see cref="BusinessModule"/> 分派）。
/// 必須冪等：Outbox 重試時可能收到相同事件。
/// </summary>
public interface IWorkflowCompletionHandler
{
    /// <summary>負責的模組代碼（不分大小寫比對）</summary>
    string BusinessModule { get; }

    Task OnCompletedAsync(WorkflowCompletedEvent completed, CancellationToken cancellationToken = default);
}

/// <summary>自動化動作節點的執行內容（<see cref="IWorkflowActionHandler"/> 的輸入）</summary>
/// <param name="DedupKey">冪等鍵（同一流程、同一節點、同一次進入固定不變）：重試時業務模組可據此避免重複執行</param>
/// <param name="Argument">流程定義中 Action 節點設定的參數字串（業務模組自行解讀，例如 JSON）</param>
public sealed record WorkflowActionContext(
    Guid ProcessId,
    string BusinessModule,
    string BusinessKey,
    string ActionKey,
    string NodeId,
    string? Argument,
    string DedupKey,
    string? InitiatorUserId,
    IReadOnlyDictionary<string, object?> Variables);

public sealed record WorkflowActionResult(bool Success, string? Message)
{
    public static WorkflowActionResult Ok(string? message = null) => new(true, message);
    public static WorkflowActionResult Fail(string message) => new(false, message);
}

/// <summary>
/// 業務模組實作的自動化動作（以 DI 註冊多個，依 <see cref="ActionKey"/> 分派）：流程走到 Action 節點時由工作流模組經 Outbox 非同步、
/// 至少一次地呼叫。必須冪等（以 <see cref="WorkflowActionContext.DedupKey"/> 判斷）；失敗會重試，最終失敗只在流程時間軸記警示，不阻擋流程。
/// </summary>
public interface IWorkflowActionHandler
{
    /// <summary>動作鍵（不分大小寫），例如 pms.cr.register-risk</summary>
    string ActionKey { get; }

    Task<WorkflowActionResult> ExecuteAsync(WorkflowActionContext context, CancellationToken cancellationToken = default);
}

/// <summary>規則判定結果</summary>
public enum WorkflowRuleDecision
{
    /// <summary>通過</summary>
    Pass = 0,

    /// <summary>須人工複核（流程條件分支可據此加簽或走較嚴格的關卡）</summary>
    ManualReview = 1,

    /// <summary>阻擋（違反硬性規則）</summary>
    Block = 2
}

/// <summary>規則判定節點的輸入</summary>
public sealed record WorkflowRuleContext(
    Guid ProcessId,
    string BusinessModule,
    string BusinessKey,
    string RuleKey,
    string NodeId,
    string? Argument,
    string? InitiatorUserId,
    IReadOnlyDictionary<string, object?> Variables);

/// <summary>規則判定結果：<paramref name="Outputs"/> 會合併進流程變數（鍵須為字母開頭的識別字）</summary>
public sealed record WorkflowRuleResult(WorkflowRuleDecision Decision, IReadOnlyList<string> Reasons, IReadOnlyDictionary<string, object?>? Outputs = null)
{
    public static WorkflowRuleResult Pass(params string[] reasons) => new(WorkflowRuleDecision.Pass, reasons);
    public static WorkflowRuleResult Review(params string[] reasons) => new(WorkflowRuleDecision.ManualReview, reasons);
    public static WorkflowRuleResult Block(params string[] reasons) => new(WorkflowRuleDecision.Block, reasons);
}

/// <summary>
/// 業務模組實作的規則評估器（以 DI 註冊多個，依 <see cref="RuleKey"/> 分派）：流程走到規則判定節點時，
/// 工作流模組在推進交易內同步呼叫（須快速、確定性、唯讀）；例外或逾時視為 ManualReview，流程不會中斷。
/// </summary>
public interface IWorkflowRuleEvaluator
{
    /// <summary>規則鍵（不分大小寫），例如 pms.gate.ssdlc</summary>
    string RuleKey { get; }

    Task<WorkflowRuleResult> EvaluateAsync(WorkflowRuleContext context, CancellationToken cancellationToken = default);
}

/// <summary>AI 初審輸入：只含流程定義白名單的變數與已遮罩的內容，不含個資與憑證</summary>
/// <param name="Instruction">流程定義中 AI 節點設定的審查重點（可為 null）</param>
/// <param name="Inputs">流程定義白名單變數（AiInputVariables）的值</param>
/// <param name="Context">業務模組放在流程變數 reviewContext 的已遮罩說明文字（可為 null）</param>
public sealed record WorkflowAiReviewRequest(
    Guid ProcessId,
    string BusinessModule,
    string BusinessKey,
    string Title,
    string? Instruction,
    IReadOnlyDictionary<string, object?> Inputs,
    string? Context);

/// <summary>AI 初審結果：<paramref name="Success"/> 為 false 代表無法產出可用結果（逾時、模型不可用、輸出無法解析），流程會降級人工</summary>
public sealed record WorkflowAiReviewResult(bool Success, int RiskScore, string? Summary, IReadOnlyList<string> Findings, string? FailureReason)
{
    public static WorkflowAiReviewResult Ok(int riskScore, string? summary, IReadOnlyList<string>? findings = null) =>
        new(true, Math.Clamp(riskScore, 0, 100), summary, findings ?? [], null);

    public static WorkflowAiReviewResult Fail(string reason) => new(false, 0, null, [], reason);
}

/// <summary>
/// AI 初審（輔助，非決策）：由具備本地模型的模組實作，WFL 以 Outbox 非同步呼叫並限制逾時；
/// 未註冊實作、逾時、例外或回報失敗時，流程自動降級（aiStatus=Fallback）並照常進入人工關卡，絕不卡住。
/// </summary>
public interface IWorkflowAiReviewer
{
    Task<WorkflowAiReviewResult> ReviewAsync(WorkflowAiReviewRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// 流程引擎抽象（預留替換為 Elsa 等外部引擎）：WFL M1 以自建輕量狀態機實作。
/// 業務模組不直接依賴此介面，只透過 <see cref="IWorkflowLauncher"/>。
/// </summary>
public interface IWorkflowEngine
{
    /// <summary>引擎名稱，例如 SGS.Lightweight</summary>
    string EngineName { get; }

    /// <summary>以已發佈定義啟動實例並推進至第一個等待點，回傳實例識別碼</summary>
    Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default);

    /// <summary>喚醒等待中的節點（書籤）並以指定出口繼續推進</summary>
    Task ResumeAsync(Guid processId, string nodeId, string outcome, CancellationToken cancellationToken = default);
}

/// <summary>未載入 SGS.Modules.WFL 時的預設實作</summary>
public sealed class NullWorkflowLauncher : IWorkflowLauncher
{
    public bool IsAvailable => false;

    public Task<bool> HasPublishedDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<WorkflowStartResult> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(WorkflowStartResult.NotAvailable);

    public Task<bool> WithdrawAsync(string businessModule, string businessKey, string byUserId, string? reason, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<WorkflowProcessState> GetStateAsync(string businessModule, string businessKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(WorkflowProcessState.None);
}
