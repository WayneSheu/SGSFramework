using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SGS.Modules.WFL.Infrastructure.Entities;

namespace SGS.Modules.WFL.Application.Engine;

/// <summary>節點類型</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NodeType
{
    Start,
    Approval,
    Condition,
    /// <summary>自動化動作節點：不需人工處理，依 <see cref="ActionKind"/> 通知、寫入流程變數或呼叫業務模組動作後自動前進</summary>
    Action,

    /// <summary>規則判定節點：呼叫業務模組登錄的 <c>IWorkflowRuleEvaluator</c>（RuleKey），結果寫入流程變數後自動前進</summary>
    Rule,

    /// <summary>AI 初審節點：非同步呼叫 IWorkflowAiReviewer 產出風險分數與摘要（僅輔助），逾時／無模型自動降級後續行</summary>
    AiReview,

    /// <summary>計時等待節點：暫停 <see cref="WorkflowNode.WaitHours"/> 個工作小時後，由排程巡檢自動續行（冷靜期、公告期）</summary>
    Wait,

    /// <summary>平行分支起點：同時進入 <see cref="WorkflowNode.ParallelBranches"/> 的各分支，全部到達（或任一到達）<see cref="WorkflowNode.JoinNodeId"/> 後才繼續</summary>
    Fork,

    /// <summary>平行分支合併點：依 <see cref="WorkflowNode.JoinMode"/> 判斷是否已可繼續，繼續時走 Next</summary>
    Join,

    /// <summary>子流程節點：以 <see cref="WorkflowNode.SubDefinitionKey"/> 起一張子流程並暫停，子流程結案後依結果走 OnApproved／OnRejected</summary>
    SubProcess,
    End
}

/// <summary>合併模式</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JoinMode
{
    /// <summary>所有分支都通過才繼續</summary>
    All,

    /// <summary>任一分支通過即繼續，其餘分支的待辦自動作廢</summary>
    Any
}

/// <summary>自動化動作類型</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ActionKind
{
    /// <summary>通知 Approvers 指定的對象（內容為 ActionArgument）</summary>
    Notify,

    /// <summary>把 VariableValue 寫入流程變數 VariableName</summary>
    SetVariable,

    /// <summary>呼叫業務模組登錄的 IWorkflowActionHandler（ActionKey），經 Outbox 非同步、至少一次</summary>
    Invoke
}

/// <summary>簽核人策略</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ApproverKind
{
    /// <summary>指定人員：Value = UserId</summary>
    User,

    /// <summary>角色成員：Value = 角色名稱</summary>
    Role,

    /// <summary>申請人主管鏈：Level = 1 直屬主管、2 隔級主管…</summary>
    InitiatorManager,

    /// <summary>指定部門主管：Value = org.Organization.Id</summary>
    DeptManager,

    /// <summary>核決矩陣：依變數 amount 與 Value（單據類型，空白時取變數 businessType）找出最低核決職級，再沿主管鏈往上取第一位符合者</summary>
    AmountMatrix,

    /// <summary>流程變數：Value = 變數名，內容為使用者 Id 陣列（或單一 Id 字串），由起單的業務模組帶入</summary>
    Variable
}

/// <summary>簽核人規格</summary>
public sealed record ApproverSpec
{
    public ApproverKind Type { get; init; }
    public string? Value { get; init; }
    public int Level { get; init; } = 1;
}

/// <summary>條件分支（When 為 JSON Logic，資料為流程變數）</summary>
public sealed record ConditionBranch
{
    public JsonNode? When { get; init; }
    public string Next { get; init; } = string.Empty;
    public string? Label { get; init; }
}

/// <summary>流程節點</summary>
public sealed record WorkflowNode
{
    public string Id { get; init; } = string.Empty;
    public NodeType Type { get; init; }
    public string? Name { get; init; }

    /// <summary>Start 節點：下一節點</summary>
    public string? Next { get; init; }

    // ---- Approval ----
    public SignMode SignMode { get; init; } = SignMode.Single;
    public IReadOnlyList<ApproverSpec> Approvers { get; init; } = [];

    /// <summary>同意出口</summary>
    public string? OnApproved { get; init; }

    /// <summary>駁回出口（未設定時視為駁回結案）</summary>
    public string? OnRejected { get; init; }

    /// <summary>是否允許退回至先前已走過的簽核關卡</summary>
    public bool AllowReturn { get; init; } = true;

    /// <summary>是否允許申請人簽核自己的單（預設否：職責分離，自動排除申請人）</summary>
    public bool AllowSelfApproval { get; init; }

    /// <summary>同一人不得簽核本流程中的多個關卡：解析時排除已在先前關卡決議過的人（流程變數 allowRepeatApprover = true 時放寬）</summary>
    public bool ExcludePriorApprovers { get; init; }

    /// <summary>簽核期限（工作小時數，排除假日；0 表不設）。逾期時由排程巡檢提醒</summary>
    public int DueHours { get; init; }

    /// <summary>逾期後每 N 個工作小時再提醒一次（0＝只提醒一次）</summary>
    public int ReminderHours { get; init; }

    /// <summary>逾期後再過 N 個工作小時升級給簽核人的上層主管（0＝不升級；需設定 DueHours）</summary>
    public int EscalateAfterHours { get; init; }

    /// <summary>是否允許簽核人加簽（前加簽／後加簽）</summary>
    public bool AllowAddSign { get; init; } = true;

    /// <summary>是否允許簽核人轉辦</summary>
    public bool AllowTransfer { get; init; } = true;

    // ---- Condition ----
    public IReadOnlyList<ConditionBranch> Branches { get; init; } = [];
    public string? Else { get; init; }

    // ---- Action ----
    public ActionKind ActionType { get; init; } = ActionKind.Notify;

    /// <summary>Invoke：業務模組動作鍵</summary>
    public string? ActionKey { get; init; }

    /// <summary>Notify：通知內容；Invoke：傳給動作的參數字串</summary>
    public string? ActionArgument { get; init; }

    /// <summary>SetVariable：目標變數名</summary>
    public string? VariableName { get; init; }

    /// <summary>SetVariable：要寫入的值</summary>
    public JsonNode? VariableValue { get; init; }

    // ---- Rule ----
    /// <summary>Rule：規則評估器鍵（對應業務模組的 IWorkflowRuleEvaluator.RuleKey）；參數字串放在 ActionArgument</summary>
    public string? RuleKey { get; init; }

    // ---- AiReview（審查重點放在 ActionArgument）----
    /// <summary>AiReview：模型逾時秒數（預設 30，限 5～300）</summary>
    public int AiTimeoutSeconds { get; init; } = 30;

    /// <summary>AiReview：高風險門檻（RiskScore 大於等於此值＝High；預設 70）</summary>
    public int AiHighRiskThreshold { get; init; } = 70;

    /// <summary>AiReview：允許送給模型的流程變數名稱（白名單；未列者一律不送出）</summary>
    public IReadOnlyList<string> AiInputVariables { get; init; } = [];

    // ---- Wait ----
    /// <summary>Wait：等待的工作小時數（1～2160，排除假日）</summary>
    public int WaitHours { get; init; }

    // ---- Fork / Join ----
    /// <summary>Fork：各分支的起始節點代碼（2～8 條，各分支節點不可交叉）</summary>
    public IReadOnlyList<string> ParallelBranches { get; init; } = [];

    /// <summary>Fork：對應的合併節點代碼</summary>
    public string? JoinNodeId { get; init; }

    /// <summary>Join：合併模式（預設全部通過）</summary>
    public JoinMode JoinMode { get; init; } = JoinMode.All;

    // ---- SubProcess（同意／駁回出口沿用 OnApproved／OnRejected）----
    /// <summary>SubProcess：子流程的定義鍵（取起單當下已發佈的最新版本）</summary>
    public string? SubDefinitionKey { get; init; }

    /// <summary>SubProcess：複製給子流程的父流程變數名稱（白名單；未列者不傳）</summary>
    public IReadOnlyList<string> SubInputVariables { get; init; } = [];

    /// <summary>SubProcess：把子流程結案結果（Approved／Rejected／Withdrawn）寫入父流程的此變數（選填）</summary>
    public string? SubOutputVariable { get; init; }

    // ---- End ----
    public ProcessStatus Outcome { get; init; } = ProcessStatus.Approved;
}

/// <summary>設計器畫布座標點</summary>
public sealed record LayoutPoint(double X, double Y);

/// <summary>設計器畫布版面（僅供圖形設計器還原位置，引擎完全不讀取）：節點座標與連線折點</summary>
public sealed record WorkflowLayout
{
    /// <summary>節點代碼 → 左上角座標</summary>
    public IReadOnlyDictionary<string, LayoutPoint>? Nodes { get; init; }

    /// <summary>連線鍵（「來源節點>出口鍵」）→ 折點（最多 2 點）</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<LayoutPoint>>? Edges { get; init; }
}

/// <summary>流程定義模型（存於 WorkflowDefinition.DefinitionJson）</summary>
public sealed record WorkflowModel
{
    public IReadOnlyList<WorkflowNode> Nodes { get; init; } = [];

    /// <summary>設計器版面（選填；舊定義沒有）</summary>
    public WorkflowLayout? Layout { get; init; }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public WorkflowNode? Find(string? id) =>
        id is null ? null : Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    public WorkflowNode? StartNode => Nodes.FirstOrDefault(n => n.Type == NodeType.Start);

    /// <summary>解析 JSON；格式錯誤時回傳 null 與錯誤訊息</summary>
    public static WorkflowModel? TryParse(string? json, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "流程定義內容為空白。";
            return null;
        }

        try
        {
            var model = JsonSerializer.Deserialize<WorkflowModel>(json, JsonOptions);
            if (model is null) error = "流程定義內容無法解析。";
            return model;
        }
        catch (JsonException ex)
        {
            error = $"流程定義 JSON 格式錯誤：{ex.Message}";
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}
