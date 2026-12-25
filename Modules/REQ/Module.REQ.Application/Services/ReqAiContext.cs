using Microsoft.Extensions.AI;
using SGS.Modules.REQ.Application.Contracts;
using SGSFramework.Core.Ai;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>REQ 呼叫 AI 閘道時的治理資訊。需求文件與逐字稿一律視為機密，不得送往雲端。</summary>
internal static class ReqAiContext
{
    public static ChatOptions Options(ReqCaller caller, string workload, Guid? projectId, float temperature)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var options = Options(workload, AiTaskPriority.High, projectId, caller.LabId, caller.UserId, caller.TraceId);
        options.Temperature = temperature;
        return options;
    }

    public static ChatOptions Options(string workload, AiTaskPriority priority, Guid? projectId, string? labId, Guid userId, string? traceId) =>
        new ChatOptions().WithAiContext(new AiRequestContext
        {
            Module = "REQ",
            Workload = workload,
            Priority = priority,
            DataClass = AiDataClass.Confidential,
            LabId = labId,
            ProjectId = projectId?.ToString(),
            UserId = userId.ToString(),
            TraceId = traceId
        });
}
