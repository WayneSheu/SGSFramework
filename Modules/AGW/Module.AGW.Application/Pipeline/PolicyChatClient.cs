using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Routing;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Application.Pipeline;

/// <summary>入口：套用工作類型政策並決定模型等級，之後各層讀到的治理資訊即為最終值。</summary>
public sealed class PolicyChatClient(IChatClient inner, IOptionsMonitor<AgwOptions> options, TimeProvider time) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        return base.GetResponseAsync(list, Prepare(list, chatOptions), cancellationToken);
    }

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        return base.GetStreamingResponseAsync(list, Prepare(list, chatOptions), cancellationToken);
    }

    private ChatOptions Prepare(IReadOnlyList<ChatMessage> messages, ChatOptions? chatOptions)
    {
        var o = options.CurrentValue;
        var context = chatOptions.GetAiContext();
        var policy = o.Workloads.GetValueOrDefault(context.Workload);
        context = context with
        {
            DataClass = policy?.DataClass ?? context.DataClass,
            Priority = policy?.Priority ?? context.Priority,
            Tier = TierRules.Resolve(policy?.Tier ?? context.Tier, messages, chatOptions, o.Routing),
            TraceId = context.TraceId ?? Activity.Current?.TraceId.ToString()
        };
        return AgwCallState.Attach(chatOptions.WithAiContext(context).WithAiTrace(new AiCallTrace(time)), new AgwCallState { GuardMode = policy?.GuardMode });
    }
}
