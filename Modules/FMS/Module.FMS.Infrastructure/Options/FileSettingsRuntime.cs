using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using SGS.Modules.FMS.Infrastructure.Dbcontexts;
using SGS.Modules.FMS.Infrastructure.Entities;

namespace SGS.Modules.FMS.Infrastructure.Options;

/// <summary>
/// 檔案管理配置的執行期覆蓋層（Singleton）：保存資料庫中的自訂配置，於 <see cref="IOptionsMonitor{TOptions}"/> 重建選項時
/// 以 PostConfigure 套用在 appsettings 繫結結果之上；<see cref="Apply"/> 同時發出變更通知，
/// 所有以 IOptionsMonitor 讀取組態的元件（含儲存體工廠）即時生效，無須重啟。
/// </summary>
public sealed class FileSettingsRuntime(IConfiguration configuration, ModuleFileCategories moduleCategories) :
    IPostConfigureOptions<FileManagementOptions>,
    IOptionsChangeTokenSource<FileManagementOptions>
{
    private readonly Lock _gate = new();
    private CancellationTokenSource _changeSource = new();
    private volatile FileSettingsDocument? _current;

    /// <summary>目前套用的自訂配置；null 表示沿用 appsettings</summary>
    public FileSettingsDocument? Current => _current;

    /// <summary>目前套用版本（資料庫 UpdatedAtUtc），供多節點輪詢判斷是否需要重新載入</summary>
    public DateTimeOffset? LoadedVersion { get; private set; }

    public string? Name => Microsoft.Extensions.Options.Options.DefaultName;

    /// <summary>僅由 appsettings / 環境變數繫結的組態（不含資料庫覆蓋）</summary>
    public FileManagementOptions GetBaseline()
    {
        var baseline = configuration.GetSection(FileManagementOptions.SectionName).Get<FileManagementOptions>() ?? new FileManagementOptions();
        moduleCategories.Configure(baseline); // 與 IOptions 繫結後相同：補入各模組宣告的分類
        return baseline;
    }

    /// <summary>模組擁有（不可由配置頁修改）的分類</summary>
    public ModuleFileCategories ModuleCategories => moduleCategories;

    /// <summary>將自訂配置套用到組態；模組擁有的分類維持原樣</summary>
    public void ApplyDocument(FileSettingsDocument document, FileManagementOptions options) => document.ApplyTo(options, moduleCategories.Codes);

    public void PostConfigure(string? name, FileManagementOptions options) => _current?.ApplyTo(options, moduleCategories.Codes);

    /// <summary>套用（或以 null 取消）自訂配置並通知選項重建</summary>
    public void Apply(FileSettingsDocument? document, DateTimeOffset? version)
    {
        CancellationTokenSource previous;
        lock (_gate)
        {
            _current = document;
            LoadedVersion = version;
            previous = _changeSource;
            _changeSource = new CancellationTokenSource();
        }

        previous.Cancel();
        previous.Dispose();
    }

    public IChangeToken GetChangeToken()
    {
        lock (_gate)
        {
            return new CancellationChangeToken(_changeSource.Token);
        }
    }
}

/// <summary>
/// 載入資料庫中的自訂配置並週期檢查版本（預設 30 秒）：多節點部署時，任一節點儲存後其他節點最慢 30 秒內生效。
/// 資料表尚未建立（遷移未完成）、資料庫暫時無法連線或自訂配置驗證不通過時，沿用目前生效的配置，不影響服務。
/// </summary>
public sealed class FileSettingsLoader(
    FileSettingsRuntime runtime,
    IDbContextFactory<FMSDbContext> dbFactory,
    IHostEnvironment environment,
    ILogger<FileSettingsLoader> logger) : BackgroundService
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 啟動初期遷移可能尚未完成，稍待再讀；之後每個週期重試
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            try
            {
                await ReloadIfChangedAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "[FMS] 載入檔案管理自訂配置失敗，沿用目前配置。");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    public async Task ReloadIfChangedAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.FileSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == FileSetting.ConfigKey, cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            // 自訂配置已被還原為預設
            if (runtime.Current is not null) runtime.Apply(null, null);
            return;
        }

        if (runtime.LoadedVersion == row.UpdatedAtUtc) return;

        var document = FileSettingsDocument.FromJson(row.Value);
        if (document is null)
        {
            logger.LogWarning("[FMS] 檔案管理自訂配置內容無法解析，已忽略。");
            return;
        }

        // 與儲存時相同的驗證：不通過就不套用，避免壞配置讓檔案服務整個失效
        var candidate = runtime.GetBaseline();
        runtime.ApplyDocument(document, candidate);
        var validation = new FileManagementOptionsValidator(environment).Validate(null, candidate);
        if (validation.Failed)
        {
            logger.LogError("[FMS] 檔案管理自訂配置驗證未通過，沿用 appsettings：{Errors}", string.Join("；", validation.Failures ?? []));
            return;
        }

        runtime.Apply(document, row.UpdatedAtUtc);
        logger.LogInformation("[FMS] 已套用檔案管理自訂配置（版本 {Version:u}）。", row.UpdatedAtUtc);
    }
}
