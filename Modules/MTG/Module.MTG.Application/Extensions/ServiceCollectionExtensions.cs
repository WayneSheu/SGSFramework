using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SGS.Modules.MTG.Application.Options;
using SGS.Modules.MTG.Application.Rules;
using SGS.Modules.MTG.Application.Services;
using SGSFramework.Core.Configurations;

namespace SGS.Modules.MTG.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 MTG Application 層：會議維護、模板與術語表、Map-Reduce 摘要與背景工作者。</summary>
    public static IServiceCollection AddModuleMtgApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // 宣告本模組擁有的檔案分類（FMS 併入組態，不在「檔案管理配置」頁維護）
        services.AddSingleton<SGSFramework.Core.FileManagement.IFileCategoryContributor, MTGFileCategories>();

        services.TryAddSingleton(TimeProvider.System);

        // AI 紀要：組態啟用時才強制檢查 Ollama 位址與切塊參數（預設關閉，不影響會議與逐字稿維護）
        services.AddValidatedOptions<MtgOptions>(MtgOptions.SectionName)
            .Validate(o => !o.Enabled || string.Equals(o.Provider, MtgOptions.ProviderOllama, StringComparison.OrdinalIgnoreCase) || o.UsesOpenAi || o.UsesGateway,
                "Meeting:Provider 只能是 Ollama、OpenAI 或 Gateway。")
            .Validate(o => !o.Enabled || o.UsesOpenAi || o.UsesGateway || InternalUrlRules.IsAllowed(o.OllamaBaseUrl),
                "Meeting:OllamaBaseUrl 必須是本機或內網位址（loopback／私有網段／單一標籤主機名）。")
            .Validate(o => !o.Enabled || !o.UsesOpenAi || InternalUrlRules.IsAllowed(o.OpenAiBaseUrl),
                "Meeting:OpenAiBaseUrl 必須是本機或內網位址（loopback／私有網段／單一標籤主機名）。")
            .Validate(o => !o.Enabled || o.UsesGateway || !string.IsNullOrWhiteSpace(o.TextModel), "Meeting:TextModel 不得為空。")
            .Validate(o => !o.Enabled || (o.ChunkChars >= 500 && o.OverlapChars >= 0 && o.OverlapChars <= o.ChunkChars / 2),
                "Meeting:ChunkChars 至少 500，且 OverlapChars 不得超過其一半。")
            // 語音轉錄：啟用時才強制檢查轉錄服務位址與上限（預設關閉，不影響貼上逐字稿與產生紀要）
            .Validate(o => !o.Whisper.Enabled || InternalUrlRules.IsAllowed(o.Whisper.BaseUrl),
                "Meeting:Whisper:BaseUrl 必須是本機或內網位址（loopback／私有網段／單一標籤主機名）。")
            .Validate(o => !o.Whisper.Enabled || (!string.IsNullOrWhiteSpace(o.Whisper.Path) && o.Whisper.Path.StartsWith('/')),
                "Meeting:Whisper:Path 必須以 / 開頭。")
            .Validate(o => !o.Whisper.Enabled || o.Whisper.MaxAudioBytes > 0, "Meeting:Whisper:MaxAudioBytes 必須大於 0。");

        services.AddHttpClient(OllamaClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan); // 逾時改由每次呼叫的 CancellationToken 控制
        services.AddHttpClient(OpenAiCompatibleClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient(WhisperHttpEngine.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton(sp => new MinutesQueue(sp.GetRequiredService<IOptions<MtgOptions>>().Value.QueueCapacity, sp.GetRequiredService<IOptions<MtgOptions>>().Value.WorkerCount));
        services.AddSingleton(sp => new TranscriptionQueue(sp.GetRequiredService<IOptions<MtgOptions>>().Value.Whisper.QueueCapacity));
        services.AddScoped<ITranscriptionEngine, WhisperHttpEngine>();
        services.AddScoped<MeetingAudioService>();
        services.AddHostedService<TranscriptionWorker>();
        // 依 Meeting:Provider 選擇文字模型服務；每次解析時才讀設定，改設定後不必重新部署程式（紀要作業每次都會重新解析）
        services.AddHttpContextAccessor();
        services.AddScoped<MtgAiScope>();
        services.AddScoped<ITextGenerator>(sp => sp.GetRequiredService<IOptionsMonitor<MtgOptions>>().CurrentValue switch
        {
            { UsesGateway: true } => ActivatorUtilities.CreateInstance<GatewayTextGenerator>(sp),
            { UsesOpenAi: true } => ActivatorUtilities.CreateInstance<OpenAiCompatibleClient>(sp),
            _ => ActivatorUtilities.CreateInstance<OllamaClient>(sp)
        });
        services.AddSingleton(sp => new AiComputeGate(sp.GetRequiredService<SGSFramework.Core.Ai.IAiTaskScheduler>()));
        services.AddScoped<SGSFramework.Core.ProjectContracts.IMeetingTranscriptSource, MeetingTranscriptSource>();
        services.AddScoped<SGSFramework.Core.Workflows.IWorkflowAiReviewer, WorkflowAiReviewer>();
        services.AddScoped<MapReduceSummarizer>();
        services.AddScoped<MeetingService>();
        services.AddScoped<MeetingAccessService>();
        services.AddScoped<ActionItemService>();
        services.AddScoped<AudioRetentionService>();
        services.AddScoped<PromptTemplateService>();
        services.AddScoped<GlossaryService>();
        services.AddScoped<MtgSeeder>();
        services.AddHostedService<MinutesWorker>();
        return services;
    }
}
