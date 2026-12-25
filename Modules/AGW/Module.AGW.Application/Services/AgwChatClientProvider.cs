using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Pipeline;
using SGS.Modules.AGW.Application.Routing;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Ai.Pipeline;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>
/// 完整版 AI 閘道，取代 Core 的基本管線。順序由外到內，<b>嚴禁調換</b>：
/// 遙測 → 政策 → 工具執行 → 快取略過與語意快取 → 額度治理 → 提示防護 → 個資遮罩 → 路由備援（每個目標：算力排程 → 韌性 → 推理控制 → Keyed 上游）。
/// </summary>
public sealed class AgwChatClientProvider : IAiChatClientProvider
{
    private readonly IOptionsMonitor<AiGatewayOptions> _core;
    private readonly TargetCatalog _catalog;
    private readonly IChatClient _pipeline;

    public AgwChatClientProvider(TargetRoutingChatClient router, TargetCatalog catalog, SemanticCache cache, ITextEmbedder embedder, BudgetLedger ledger,
        IUsageRecorder recorder, IOptionsMonitor<AiGatewayOptions> core, IOptionsMonitor<AgwOptions> agw, ILoggerFactory loggerFactory, TimeProvider time)
    {
        _core = core;
        _catalog = catalog;
        _pipeline = new ChatClientBuilder(router)
            .UseOpenTelemetry(loggerFactory, AiTelemetry.SourceName, c => c.EnableSensitiveData = false)
            .Use(inner => new PolicyChatClient(inner, agw, time))
            // 工具執行在治理與防護之外側：每一輪（含工具回傳的內容）都重新檢查額度、注入與個資
            .UseFunctionInvocation(loggerFactory, c =>
            {
                c.FunctionInvoker = ToolTracing.InvokeAsync;
                c.MaximumIterationsPerRequest = ToolTracing.MaxIterations;
            })
            .Use(inner => new SemanticCacheChatClient(inner, cache, embedder, catalog, recorder, agw, time))
            .Use(inner => new GovernanceChatClient(inner, ledger, recorder, core, time))
            .Use(inner => new PromptGuardChatClient(inner, agw, loggerFactory.CreateLogger<PromptGuardChatClient>()))
            .Use(inner => new PiiMaskingChatClient(inner, core, loggerFactory.CreateLogger<PiiMaskingChatClient>()))
            .Build();
    }

    public bool IsEnabled => _core.CurrentValue.Enabled;

    /// <summary>首選地端目標的模型名稱（顯示用）；實際使用的模型以回應的 ModelId 為準。</summary>
    public string ModelName => _catalog.Current.Targets.FirstOrDefault(t => !t.IsCloud)?.Endpoint.Model ?? _core.CurrentValue.Model;

    public IChatClient GetChatClient() => _pipeline;
}
