using System.Text.RegularExpressions;
using SGSFramework.DynamicForms.Logic;

namespace SGS.Modules.WFL.Application.Engine;

/// <summary>流程定義靜態驗證（送審 / 發佈前執行）：結構完整、出口皆連線、無孤立節點、簽核人設定合法。</summary>
public static partial class WorkflowDefinitionValidator
{
    public const int MaxNodes = 100;
    public const int MaxApproversPerNode = 20;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_\\-]{0,99}$")]
    private static partial Regex NodeIdPattern();

    [GeneratedRegex("^[a-z][a-z0-9]*(\\.[a-z0-9][a-z0-9\\-]*){0,5}$")]
    private static partial Regex DefinitionKeyPattern();

    public static bool IsValidDefinitionKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= 100 && DefinitionKeyPattern().IsMatch(key);

    public const double MaxLayoutCoordinate = 20000;
    public const int MaxEdgeBendPoints = 2;

    /// <summary>設計器版面：座標須為有限數值且在範圍內；不存在的節點鍵直接忽略（不報錯）</summary>
    private static void ValidateLayout(WorkflowModel model, List<string> errors)
    {
        if (model.Layout is null) return;

        static bool Bad(LayoutPoint? p) =>
            p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y)
            || Math.Abs(p.X) > MaxLayoutCoordinate || Math.Abs(p.Y) > MaxLayoutCoordinate;

        if (model.Layout.Nodes is { } nodes && nodes.Any(kv => Bad(kv.Value)))
            errors.Add($"畫布座標不正確（須為數值，範圍 ±{MaxLayoutCoordinate:0}）。");

        if (model.Layout.Edges is { } edges)
        {
            if (edges.Any(kv => kv.Value is null || kv.Value.Count > MaxEdgeBendPoints))
                errors.Add($"連線折點每條最多 {MaxEdgeBendPoints} 個。");
            else if (edges.Any(kv => kv.Value.Any(Bad)))
                errors.Add($"連線折點座標不正確（須為數值，範圍 ±{MaxLayoutCoordinate:0}）。");
        }
    }

    public static IReadOnlyList<string> Validate(WorkflowModel? model)
    {
        var errors = new List<string>();
        if (model is null)
        {
            errors.Add("流程定義為空白。");
            return errors;
        }

        if (model.Nodes.Count == 0) errors.Add("流程至少需要一個節點。");
        if (model.Nodes.Count > MaxNodes) errors.Add($"節點數不可超過 {MaxNodes}。");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in model.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id) || !NodeIdPattern().IsMatch(node.Id))
                errors.Add($"節點代碼「{node.Id}」格式不正確（英文字母開頭，僅限英數、底線、連字號）。");
            else if (!ids.Add(node.Id))
                errors.Add($"節點代碼「{node.Id}」重複。");
        }

        ValidateLayout(model, errors);

        var starts = model.Nodes.Count(n => n.Type == NodeType.Start);
        if (starts != 1) errors.Add("流程必須恰好有一個起點。");
        if (!model.Nodes.Any(n => n.Type == NodeType.End)) errors.Add("流程至少需要一個結束節點。");
        if (!model.Nodes.Any(n => n.Type == NodeType.Approval)) errors.Add("流程至少需要一個簽核關卡。");

        void RequireTarget(WorkflowNode node, string? target, string label, bool optional = false)
        {
            if (target is null)
            {
                if (!optional) errors.Add($"節點「{node.Id}」未設定{label}。");
                return;
            }

            var t = model.Find(target);
            if (t is null) errors.Add($"節點「{node.Id}」的{label}指向不存在的節點「{target}」。");
            else if (t.Type == NodeType.Start) errors.Add($"節點「{node.Id}」的{label}不可指向起點。");
        }

        foreach (var node in model.Nodes)
        {
            switch (node.Type)
            {
                case NodeType.Start:
                    RequireTarget(node, node.Next, "下一節點");
                    break;
                case NodeType.Approval:
                    if (string.IsNullOrWhiteSpace(node.Name)) errors.Add($"簽核關卡「{node.Id}」未設定名稱。");
                    RequireTarget(node, node.OnApproved, "同意出口");
                    RequireTarget(node, node.OnRejected, "駁回出口", optional: true);
                    ValidateApprovers(node, errors);
                    if (node.DueHours is < 0 or > 24 * 90) errors.Add($"簽核關卡「{node.Id}」的期限需介於 0～2160 小時。");
                    if (node.ReminderHours is < 0 or > 24 * 90) errors.Add($"簽核關卡「{node.Id}」的提醒間隔需介於 0～2160 小時。");
                    if (node.EscalateAfterHours is < 0 or > 24 * 90) errors.Add($"簽核關卡「{node.Id}」的升級時數需介於 0～2160 小時。");
                    if (node.EscalateAfterHours > 0 && node.DueHours <= 0) errors.Add($"簽核關卡「{node.Id}」設定了升級時數，必須同時設定簽核期限。");
                    break;
                case NodeType.Action:
                    RequireTarget(node, node.Next, "下一節點");
                    ValidateAction(node, errors);
                    break;
                case NodeType.Rule:
                    RequireTarget(node, node.Next, "下一節點");
                    if (string.IsNullOrWhiteSpace(node.RuleKey) || node.RuleKey.Length > 100 || !ActionKeyPattern().IsMatch(node.RuleKey))
                        errors.Add($"規則節點「{node.Id}」的規則鍵格式不正確（小寫英數，可用 . 或 - 分段）。");
                    if (node.ActionArgument is { Length: > 2000 }) errors.Add($"規則節點「{node.Id}」的參數不可超過 2000 字。");
                    break;
                case NodeType.AiReview:
                    RequireTarget(node, node.Next, "下一節點");
                    if (node.AiTimeoutSeconds is < 5 or > 300) errors.Add($"AI 初審節點「{node.Id}」的逾時秒數需介於 5～300。");
                    if (node.AiHighRiskThreshold is < 1 or > 100) errors.Add($"AI 初審節點「{node.Id}」的高風險門檻需介於 1～100。");
                    if (node.AiInputVariables.Count > 30) errors.Add($"AI 初審節點「{node.Id}」的輸入變數不可超過 30 個。");
                    if (node.AiInputVariables.Any(v => string.IsNullOrWhiteSpace(v) || !VariableNamePattern().IsMatch(v)))
                        errors.Add($"AI 初審節點「{node.Id}」的輸入變數名稱格式不正確。");
                    if (node.ActionArgument is { Length: > 2000 }) errors.Add($"AI 初審節點「{node.Id}」的審查重點不可超過 2000 字。");
                    break;
                case NodeType.Condition:
                    if (node.Branches.Count == 0) errors.Add($"條件節點「{node.Id}」至少需要一個分支。");
                    foreach (var branch in node.Branches)
                    {
                        RequireTarget(node, branch.Next, "分支出口");
                        ValidateLogic(node, branch.When, errors);
                    }

                    RequireTarget(node, node.Else, "預設出口");
                    break;
                case NodeType.Wait:
                    RequireTarget(node, node.Next, "下一節點");
                    if (node.WaitHours is < 1 or > 24 * 90) errors.Add($"等待節點「{node.Id}」的等待時數需介於 1～2160 個工作小時。");
                    break;
                case NodeType.SubProcess:
                    ValidateSubProcess(node, errors);
                    RequireTarget(node, node.OnApproved, "子流程核准後出口");
                    RequireTarget(node, node.OnRejected, "子流程駁回後出口", optional: true);
                    break;
                case NodeType.Fork:
                    if (node.ParallelBranches.Count is < 2 or > MaxParallelBranches) errors.Add($"平行分支「{node.Id}」需有 2～{MaxParallelBranches} 條分支。");
                    if (node.ParallelBranches.Distinct(StringComparer.Ordinal).Count() != node.ParallelBranches.Count) errors.Add($"平行分支「{node.Id}」的分支起點不可重複。");
                    foreach (var b in node.ParallelBranches) RequireTarget(node, b, "分支起點");
                    RequireTarget(node, node.JoinNodeId, "合併節點");
                    if (node.JoinNodeId is not null && model.Find(node.JoinNodeId) is { Type: not NodeType.Join })
                        errors.Add($"平行分支「{node.Id}」的合併節點「{node.JoinNodeId}」不是合併類型。");
                    break;
                case NodeType.Join:
                    RequireTarget(node, node.Next, "下一節點");
                    break;
                case NodeType.End:
                    break;
            }
        }

        if (errors.Count == 0) ValidateParallel(model, errors);
        if (errors.Count == 0) ValidateReachability(model, errors);
        return errors;
    }

    public const int MaxParallelBranches = 8;

    /// <summary>
    /// 平行分支結構：每個 Fork 的各分支只能含簽核／條件／動作節點、彼此不交叉、最終都抵達該 Fork 的 Join；
    /// 分支內簽核關卡的駁回出口只能是結束節點（駁回＝整張單駁回）；不可巢狀；每個 Join 恰屬於一個 Fork。
    /// </summary>
    private static void ValidateParallel(WorkflowModel model, List<string> errors)
    {
        var forks = model.Nodes.Where(n => n.Type == NodeType.Fork).ToList();
        foreach (var join in model.Nodes.Where(n => n.Type == NodeType.Join))
        {
            var owners = forks.Count(f => string.Equals(f.JoinNodeId, join.Id, StringComparison.Ordinal));
            if (owners != 1) errors.Add($"合併節點「{join.Id}」必須恰好被一個平行分支節點引用。");
        }

        var owned = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fork in forks)
        {
            foreach (var start in fork.ParallelBranches)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var stack = new Stack<string>();
                stack.Push(start);
                var reachesJoin = false;
                while (stack.Count > 0)
                {
                    var id = stack.Pop();
                    if (string.Equals(id, fork.JoinNodeId, StringComparison.Ordinal)) { reachesJoin = true; continue; }
                    if (!seen.Add(id)) continue;
                    var node = model.Find(id);
                    if (node is null) continue;
                    switch (node.Type)
                    {
                        case NodeType.Approval:
                            if (node.OnRejected is not null && model.Find(node.OnRejected) is not { Type: NodeType.End })
                                errors.Add($"平行分支內的簽核關卡「{node.Id}」的駁回出口必須是結束節點或留空。");
                            if (node.OnApproved is not null) stack.Push(node.OnApproved);
                            break;
                        case NodeType.Condition:
                        case NodeType.Action:
                            foreach (var t in Targets(node)) stack.Push(t);
                            break;
                        default:
                            errors.Add($"平行分支「{fork.Id}」的分支內不可含「{node.Id}」（{node.Type}）；分支只能有簽核、條件、動作節點並抵達合併節點。");
                            break;
                    }
                }

                if (!reachesJoin) errors.Add($"平行分支「{fork.Id}」的分支「{start}」無法抵達合併節點「{fork.JoinNodeId}」。");
                foreach (var id in seen)
                {
                    if (owned.TryGetValue(id, out var other) && other != $"{fork.Id}/{start}")
                        errors.Add($"節點「{id}」同時屬於多條平行分支（{other}、{fork.Id}/{start}），分支不可交叉。");
                    else owned[id] = $"{fork.Id}/{start}";
                }
            }
        }
    }

    private static void ValidateApprovers(WorkflowNode node, List<string> errors, bool requireAtLeastOne = true)
    {
        if (node.Approvers.Count == 0)
        {
            if (requireAtLeastOne) errors.Add($"簽核關卡「{node.Id}」未設定簽核人。");
            return;
        }

        if (node.Approvers.Count > MaxApproversPerNode) errors.Add($"簽核關卡「{node.Id}」的簽核人設定不可超過 {MaxApproversPerNode} 筆。");

        foreach (var a in node.Approvers)
        {
            switch (a.Type)
            {
                case ApproverKind.User:
                case ApproverKind.Role:
                    if (string.IsNullOrWhiteSpace(a.Value)) errors.Add($"簽核關卡「{node.Id}」的{(a.Type == ApproverKind.User ? "指定人員" : "角色")}未填寫。");
                    break;
                case ApproverKind.DeptManager:
                    if (!int.TryParse(a.Value, out var orgId) || orgId <= 0) errors.Add($"簽核關卡「{node.Id}」的部門主管需指定組織代碼。");
                    break;
                case ApproverKind.InitiatorManager:
                    if (a.Level is < 1 or > 10) errors.Add($"簽核關卡「{node.Id}」的主管層級需介於 1～10。");
                    break;
                case ApproverKind.Variable:
                    if (string.IsNullOrWhiteSpace(a.Value) || !VariableNamePattern().IsMatch(a.Value))
                        errors.Add($"簽核關卡「{node.Id}」的流程變數名稱未填寫或格式不正確。");
                    break;
                case ApproverKind.AmountMatrix:
                    break;
            }
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex VariableNamePattern();

    [GeneratedRegex("^[a-z][a-z0-9]*([.\\-][a-z0-9]+){0,5}$")]
    private static partial Regex ActionKeyPattern();

    /// <summary>子流程子單的業務單號為「父流程 Id（32 碼）:節點代碼」，須落在 64 字上限內，因此節點代碼最多 31 字</summary>
    public const int MaxSubProcessNodeIdLength = 31;
    public const int MaxSubInputVariables = 30;

    private static void ValidateSubProcess(WorkflowNode node, List<string> errors)
    {
        if (!IsValidDefinitionKey(node.SubDefinitionKey))
            errors.Add($"子流程節點「{node.Id}」的子流程定義鍵未填寫或格式不正確。");
        if (node.Id.Length > MaxSubProcessNodeIdLength)
            errors.Add($"子流程節點「{node.Id}」的代碼不可超過 {MaxSubProcessNodeIdLength} 字。");
        if (node.SubInputVariables.Count > MaxSubInputVariables)
            errors.Add($"子流程節點「{node.Id}」的輸入變數不可超過 {MaxSubInputVariables} 個。");
        if (node.SubInputVariables.Any(v => string.IsNullOrWhiteSpace(v) || !VariableNamePattern().IsMatch(v)))
            errors.Add($"子流程節點「{node.Id}」的輸入變數名稱格式不正確。");
        if (!string.IsNullOrEmpty(node.SubOutputVariable) && !VariableNamePattern().IsMatch(node.SubOutputVariable))
            errors.Add($"子流程節點「{node.Id}」的結果變數名稱格式不正確。");
    }

    private static void ValidateAction(WorkflowNode node, List<string> errors)
    {
        switch (node.ActionType)
        {
            case ActionKind.Notify:
                if (node.Approvers.Count == 0) errors.Add($"動作節點「{node.Id}」（通知）未設定通知對象。");
                if (node.Approvers.Count > MaxApproversPerNode) errors.Add($"動作節點「{node.Id}」的通知對象不可超過 {MaxApproversPerNode} 筆。");
                if (string.IsNullOrWhiteSpace(node.ActionArgument)) errors.Add($"動作節點「{node.Id}」（通知）未填寫通知內容。");
                ValidateApprovers(node, errors, requireAtLeastOne: false);
                break;
            case ActionKind.SetVariable:
                if (string.IsNullOrWhiteSpace(node.VariableName) || !VariableNamePattern().IsMatch(node.VariableName))
                    errors.Add($"動作節點「{node.Id}」（寫入變數）的變數名稱未填寫或格式不正確。");
                break;
            case ActionKind.Invoke:
                if (string.IsNullOrWhiteSpace(node.ActionKey) || node.ActionKey.Length > 100 || !ActionKeyPattern().IsMatch(node.ActionKey))
                    errors.Add($"動作節點「{node.Id}」（呼叫業務動作）的動作鍵未填寫或格式不正確（小寫英數，可用 . 與 - 分段）。");
                if (node.ActionArgument is { Length: > 2000 }) errors.Add($"動作節點「{node.Id}」的參數不可超過 2000 字。");
                break;
        }
    }

    private static void ValidateLogic(WorkflowNode node, System.Text.Json.Nodes.JsonNode? rule, List<string> errors)
    {
        if (rule is null)
        {
            errors.Add($"條件節點「{node.Id}」有分支未設定條件。");
            return;
        }

        try
        {
            // 以空資料試算：只檢查運算子是否合法，不在乎結果
            _ = JsonLogic.Apply(rule.DeepClone(), new System.Text.Json.Nodes.JsonObject());
        }
        catch (JsonLogicException ex)
        {
            errors.Add($"條件節點「{node.Id}」的條件不合法：{ex.Message}");
        }
    }

    /// <summary>自起點可抵達所有節點，且每個簽核關卡都能抵達結束節點</summary>
    private static void ValidateReachability(WorkflowModel model, List<string> errors)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        var start = model.StartNode;
        if (start is null) return;
        queue.Enqueue(start.Id);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!reached.Add(id)) continue;
            foreach (var next in Targets(model.Find(id))) queue.Enqueue(next);
        }

        foreach (var orphan in model.Nodes.Where(n => !reached.Contains(n.Id)))
            errors.Add($"節點「{orphan.Id}」無法自起點抵達。");

        foreach (var node in model.Nodes.Where(n => n.Type != NodeType.End && reached.Contains(n.Id)))
        {
            if (!CanReachEnd(model, node.Id)) errors.Add($"節點「{node.Id}」無法抵達任何結束節點。");
        }
    }

    private static bool CanReachEnd(WorkflowModel model, string fromId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(fromId);
        while (stack.Count > 0)
        {
            var node = model.Find(stack.Pop());
            if (node is null || !seen.Add(node.Id)) continue;
            if (node.Type == NodeType.End) return true;
            foreach (var t in Targets(node)) stack.Push(t);
        }

        return false;
    }

    public static IEnumerable<string> Targets(WorkflowNode? node)
    {
        if (node is null) yield break;
        switch (node.Type)
        {
            case NodeType.Start:
                if (node.Next is not null) yield return node.Next;
                break;
            case NodeType.Approval:
            case NodeType.SubProcess:
                if (node.OnApproved is not null) yield return node.OnApproved;
                if (node.OnRejected is not null) yield return node.OnRejected;
                break;
            case NodeType.Action:
            case NodeType.Rule:
            case NodeType.AiReview:
            case NodeType.Wait:
            case NodeType.Join:
                if (node.Next is not null) yield return node.Next;
                break;
            case NodeType.Fork:
                foreach (var b in node.ParallelBranches) yield return b;
                break;
            case NodeType.Condition:
                foreach (var b in node.Branches) yield return b.Next;
                if (node.Else is not null) yield return node.Else;
                break;
        }
    }
}
