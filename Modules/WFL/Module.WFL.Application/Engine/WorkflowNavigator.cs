using System.Text.Json.Nodes;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.DynamicForms.Logic;

namespace SGS.Modules.WFL.Application.Engine;

/// <summary>推進結果：停在某個簽核節點（書籤）、或抵達結束節點、或錯誤</summary>
public sealed record NavigationResult(WorkflowNode? WaitAt, ProcessStatus? EndOutcome, string? Error)
{
    /// <summary>推進途中穿越的 Action 節點（依序）</summary>
    public IReadOnlyList<WorkflowNode> Actions { get; init; } = [];

    /// <summary>停在需由系統處理的節點（Rule）：呼叫端評估後以 <see cref="WorkflowNavigator.Walk"/> 自該節點的 Next 續行</summary>
    public WorkflowNode? SystemNode { get; init; }

    /// <summary>停在平行分支起點（Fork）：呼叫端為每個分支各自推進並建立關卡</summary>
    public WorkflowNode? ForkAt { get; init; }

    /// <summary>抵達合併點（Join）：呼叫端登記該分支到達，條件滿足才自 Join.Next 繼續</summary>
    public WorkflowNode? JoinAt { get; init; }

    /// <summary>SetVariable 節點修改後的流程變數（無修改時為 null）</summary>
    public JsonNode? UpdatedVariables { get; init; }

    public bool IsError => Error is not null;
    public static NavigationResult Wait(WorkflowNode node) => new(node, null, null);
    public static NavigationResult System(WorkflowNode node) => new(null, null, null) { SystemNode = node };
    public static NavigationResult Fork(WorkflowNode node) => new(null, null, null) { ForkAt = node };
    public static NavigationResult Join(WorkflowNode node) => new(null, null, null) { JoinAt = node };
    public static NavigationResult End(ProcessStatus outcome) => new(null, outcome, null);
    public static NavigationResult Fail(string error) => new(null, null, error);
}

/// <summary>
/// 純函式流程推進：從指定節點出發，自動穿越 Start / Condition 節點，直到停在 Approval 節點或抵達 End。
/// 不做任何 I/O，方便單元測試；在途單以起單時的定義版本推進（Side-by-Side）。
/// </summary>
public static class WorkflowNavigator
{
    /// <summary>防止定義資料異常造成無窮迴圈的最大穿越節點數</summary>
    public const int MaxHops = 64;

    /// <summary>自起點推進至第一個等待點</summary>
    public static NavigationResult FromStart(WorkflowModel model, JsonNode? variables)
    {
        ArgumentNullException.ThrowIfNull(model);
        var start = model.StartNode;
        return start is null ? NavigationResult.Fail("流程定義缺少起點。") : Walk(model, start.Next, variables);
    }

    /// <summary>簽核關卡決議後推進：同意走 OnApproved，駁回走 OnRejected（未設定時駁回結案）</summary>
    public static NavigationResult AfterDecision(WorkflowModel model, WorkflowNode approvalNode, bool approved, JsonNode? variables)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(approvalNode);

        if (approved)
        {
            return approvalNode.OnApproved is null
                ? NavigationResult.Fail($"節點 {approvalNode.Id} 未設定同意出口。")
                : Walk(model, approvalNode.OnApproved, variables);
        }

        return approvalNode.OnRejected is null
            ? NavigationResult.End(ProcessStatus.Rejected)
            : Walk(model, approvalNode.OnRejected, variables);
    }

    /// <summary>自指定節點 ID 開始穿越（該節點本身若為 Approval 即停在該處）</summary>
    public static NavigationResult Walk(WorkflowModel model, string? nodeId, JsonNode? variables)
    {
        ArgumentNullException.ThrowIfNull(model);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = nodeId;
        var actions = new List<WorkflowNode>();
        JsonNode? working = variables;
        var changed = false;

        NavigationResult Done(NavigationResult r) => r with { Actions = actions, UpdatedVariables = changed ? working : null };

        for (var hop = 0; hop < MaxHops; hop++)
        {
            var node = model.Find(currentId);
            if (node is null) return NavigationResult.Fail($"找不到節點 {currentId ?? "(null)"}。");
            if (!visited.Add(node.Id)) return NavigationResult.Fail($"流程在節點 {node.Id} 形成無簽核關卡的迴圈。");

            switch (node.Type)
            {
                case NodeType.Approval:
                    return Done(NavigationResult.Wait(node));
                case NodeType.End:
                    return Done(NavigationResult.End(node.Outcome == ProcessStatus.Rejected ? ProcessStatus.Rejected : ProcessStatus.Approved));
                case NodeType.Start:
                    currentId = node.Next;
                    break;
                case NodeType.Action:
                    actions.Add(node);
                    if (node.ActionType == ActionKind.SetVariable && !string.IsNullOrWhiteSpace(node.VariableName))
                    {
                        if (!changed)
                        {
                            working = working is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
                            changed = true;
                        }

                        if (working is JsonObject target) target[node.VariableName] = node.VariableValue?.DeepClone();
                    }

                    currentId = node.Next;
                    break;
                case NodeType.Rule:
                case NodeType.AiReview:
                case NodeType.Wait:
                case NodeType.SubProcess:
                    return Done(NavigationResult.System(node));
                case NodeType.Fork:
                    return Done(NavigationResult.Fork(node));
                case NodeType.Join:
                    return Done(NavigationResult.Join(node));
                case NodeType.Condition:
                    currentId = SelectBranch(node, working, out var error);
                    if (error is not null) return NavigationResult.Fail(error);
                    break;
                default:
                    return NavigationResult.Fail($"不支援的節點類型 {node.Type}。");
            }
        }

        return NavigationResult.Fail("流程穿越節點數超過上限。");
    }

    /// <summary>依序評估分支條件（JSON Logic），第一個成立者勝出；都不成立走 Else</summary>
    public static string? SelectBranch(WorkflowNode node, JsonNode? variables, out string? error)
    {
        ArgumentNullException.ThrowIfNull(node);
        error = null;
        foreach (var branch in node.Branches)
        {
            try
            {
                // JSON Logic 會讀取節點內容，傳入複本避免共用的變數樹被掛到其他父節點
                if (JsonLogic.Truthy(branch.When?.DeepClone(), variables?.DeepClone())) return branch.Next;
            }
            catch (JsonLogicException ex)
            {
                error = $"條件節點 {node.Id} 的條件運算失敗：{ex.Message}";
                return null;
            }
        }

        if (node.Else is null) error = $"條件節點 {node.Id} 沒有任何分支成立，且未設定預設出口。";
        return node.Else;
    }
}
