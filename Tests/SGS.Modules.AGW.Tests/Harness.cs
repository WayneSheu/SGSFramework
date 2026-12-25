using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Extensions;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Services;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGS.Modules.AIC.Application.Extensions;
using SGSFramework.Core.Ai;

namespace SGS.Modules.AGW.Tests;

/// <summary>記錄每次到達最底層上游的呼叫；端點由路由層附加。</summary>
internal sealed class StubUpstream : IChatClient
{
    public sealed record Call(string? Endpoint, bool IsCloud, IReadOnlyList<ChatMessage> Messages);

    public ConcurrentQueue<Call> Calls { get; } = new();
    public Func<Call, CancellationToken, Task<string>> Respond { get; set; } = (_, _) => Task.FromResult("ok");

    /// <summary>串流：回傳每一段；null 代表在此拋出暫時性錯誤。</summary>
    public Func<Call, IEnumerable<string?>> Stream { get; set; } = _ => ["a", "b"];

    private Call Track(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var e = options.GetAiEndpoint();
        var call = new Call(e?.Name, e?.IsCloud ?? false, messages.ToList());
        Calls.Enqueue(call);
        return call;
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        new(new ChatMessage(ChatRole.Assistant, await Respond(Track(messages, options), cancellationToken)))
        {
            Usage = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 50 }
        };

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var part in Stream(Track(messages, options)))
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, part ?? throw Transient());
        }
    }

    public static HttpRequestException Transient() => new("down", null, HttpStatusCode.ServiceUnavailable);
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

internal sealed class StubEmbedder : ITextEmbedder
{
    public Func<string, float[]?> Embed { get; set; } = _ => null;
    public Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default) => Task.FromResult(Embed(text));
}

internal sealed class Harness : IDisposable
{
    private readonly ServiceProvider _sp;

    public Harness(Dictionary<string, string?>? settings = null, bool agw = true, bool aic = false, bool validate = true, IChatClient? upstream = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["AiGateway:Enabled"] = "true",
            ["AiGateway:BaseUrl"] = "http://localhost:1234/v1",
            ["AiGateway:Model"] = "base",
            ["AiGateway:MaxRetries"] = "0"
        };
        foreach (var (k, v) in settings ?? []) values[k] = v;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddKeyedSingleton<IChatClient>(AiServiceKeys.UpstreamRawChatClient, upstream ?? Upstream);
        services.AddSGSFrameworkAi();
        if (agw)
        {
            services.AddModuleAgwApplication(configuration);
            services.Replace(ServiceDescriptor.Singleton<ITextEmbedder>(Embedder));
        }
        if (aic) services.AddModuleAicApplication();
        // 停用啟動驗證：用來證明即使組態錯誤，執行期防線仍然有效
        if (!validate)
        {
            services.RemoveAll<IValidateOptions<AiGatewayOptions>>();
            services.RemoveAll<IValidateOptions<AgwOptions>>();
        }
        services.RemoveAll<IHostedService>();
        _sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Client = _sp.GetRequiredService<IAiChatClientProvider>().GetChatClient();
    }

    public StubUpstream Upstream { get; } = new();
    public StubEmbedder Embedder { get; } = new();
    public IChatClient Client { get; }
    public T Get<T>() where T : notnull => _sp.GetRequiredService<T>();

    /// <summary>已寫入佇列的用量紀錄。</summary>
    public List<AiUsageRecord> Usage()
    {
        var list = new List<AiUsageRecord>();
        while (Get<UsageQueue>().Reader.TryRead(out var r)) list.Add(r);
        return list;
    }

    /// <summary>地端 local 與雲端 cloud 兩個目標；雲端外送全部開啟。</summary>
    public static Dictionary<string, string?> LocalAndCloud(params (string Key, string? Value)[] overrides)
    {
        var s = new Dictionary<string, string?>
        {
            ["AiGateway:Cloud:Enabled"] = "true",
            ["AiGateway:Cloud:AllowedHosts:0"] = "api.example.com",
            ["AiGateway:Targets:local:BaseUrl"] = "http://localhost:1234/v1",
            ["AiGateway:Targets:local:Model"] = "local-model",
            ["AiGateway:Targets:cloud:Kind"] = "Cloud",
            ["AiGateway:Targets:cloud:BaseUrl"] = "https://api.example.com/v1",
            ["AiGateway:Targets:cloud:Model"] = "cloud-model",
            ["AiGateway:Targets:cloud:Order"] = "1",
            ["AiGateway:Targets:cloud:InputCostPer1K"] = "1",
            ["AiGateway:Targets:cloud:OutputCostPer1K"] = "2",
            ["AiGateway:Routing:Strategy"] = "LocalFirst",
            ["AiGateway:Governance:CloudMonthlyCostLimit"] = "1000"
        };
        foreach (var (k, v) in overrides) s[k] = v;
        return s;
    }

    public Harness LoadedLedger(params BudgetRule[] rules)
    {
        Get<BudgetLedger>().Load(rules, [], 0);
        return this;
    }

    public void Dispose() => _sp.Dispose();
}

internal static class Ctx
{
    public static ChatOptions Of(AiDataClass data = AiDataClass.Public, AiCacheScope cache = AiCacheScope.None, string? lab = null, string? user = null,
        TimeSpan? wait = null, AiTaskPriority priority = AiTaskPriority.High, string workload = "tst.qa", bool bypass = false, AiModelTier tier = AiModelTier.Auto) =>
        new ChatOptions().WithAiContext(new AiRequestContext
        {
            Module = "TST", Workload = workload, DataClass = data, CacheScope = cache, LabId = lab, UserId = user,
            MaxQueueWait = wait, Priority = priority, BypassCache = bypass, Tier = tier
        });
}
