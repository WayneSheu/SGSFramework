using System.Globalization;
using SGS.Modules.QTN.Application.Rules;
using SGS.Modules.QTN.Infrastructure.Entities;
using SGSFramework.Core.Workflows;

namespace SGS.Modules.QTN.Application.Services;

/// <summary>
/// 規則 qtn.margin.policy：依流程變數 finalPrice、marginRate、specialApproval 套用毛利燈號政策。
/// 毛利低於鎖定下限且未特批＝Block；黃燈／紅燈＝ManualReview；綠燈＝Pass。輸出 marginLight。
/// </summary>
public sealed class QuoteMarginRuleEvaluator : IWorkflowRuleEvaluator
{
    public string RuleKey => "qtn.margin.policy";

    public Task<WorkflowRuleResult> EvaluateAsync(WorkflowRuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryDecimal(context.Variables, "finalPrice", out var price) || !TryDecimal(context.Variables, "marginRate", out var margin))
            return Task.FromResult(WorkflowRuleResult.Review("流程變數缺少 finalPrice 或 marginRate，無法套用毛利政策。"));

        var special = context.Variables.TryGetValue("specialApproval", out var s) && string.Equals(s?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        var evaluation = MarginLightPolicy.Evaluate(price, margin, ipBuyout: false, special);
        var outputs = new Dictionary<string, object?> { ["marginLight"] = evaluation.Light.ToString() };

        var result = evaluation.Blocked
            ? new WorkflowRuleResult(WorkflowRuleDecision.Block, [evaluation.BlockReason ?? "毛利率低於鎖定下限"], outputs)
            : evaluation.Light >= MarginLight.Yellow
                ? new WorkflowRuleResult(WorkflowRuleDecision.ManualReview, [$"毛利燈號 {MarginLightPolicy.LightName(evaluation.Light)}，須提高審批層級"], outputs)
                : new WorkflowRuleResult(WorkflowRuleDecision.Pass, [], outputs);
        return Task.FromResult(result);
    }

    private static bool TryDecimal(IReadOnlyDictionary<string, object?> variables, string name, out decimal value)
    {
        value = 0;
        return variables.TryGetValue(name, out var raw) && raw is not null
            && decimal.TryParse(raw.ToString()?.Trim('"'), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
    }
}
