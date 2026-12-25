using Microsoft.Extensions.AI;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Pipeline;

/// <summary>執行模型要求的工具並留下追蹤步驟；MCP 工具也是 <see cref="AIFunction"/>，接入後自動記錄。只記錄名稱、耗時與結果，不記錄參數與回傳內容。</summary>
public static class ToolTracing
{
    /// <summary>單一請求最多來回幾次，避免模型反覆呼叫工具。</summary>
    public const int MaxIterations = 10;

    public static async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var trace = context.Options.GetAiTrace();
        var started = trace?.Start();
        try
        {
            var result = await context.Function.InvokeAsync(context.Arguments, cancellationToken).ConfigureAwait(false);
            trace?.Add(AiStepKind.Tool, context.Function.Name, AiStepStatus.Ok, started);
            return result;
        }
        catch (Exception ex)
        {
            trace?.Add(AiStepKind.Tool, context.Function.Name, AiStepStatus.Failed, started, error: AiErrorRules.Classify(ex, cancellationToken.IsCancellationRequested));
            throw;
        }
    }
}
