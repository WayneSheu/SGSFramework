using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.FMS.Infrastructure.Dbcontexts;
using SGS.Modules.FMS.Infrastructure.Entities;
using SGS.Modules.FMS.Infrastructure.Options;
using SGS.Modules.FMS.Infrastructure.Storage;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Paginations;

namespace SGS.Modules.FMS.Application.Services;

/// <summary>儲存目標機密的設定狀態（只回報「是否已設定」，絕不回傳機密本身）</summary>
public sealed record TargetSecretStatus(bool S3KeysConfigured, bool AzureConnectionConfigured);

/// <summary>模組擁有分類的唯讀摘要（生效值）</summary>
public sealed record ModuleCategoryView(
    string Code, string ModuleName, string Target, string? Container, string[] AllowedExtensions,
    long? MaxFileSizeBytes, bool Encrypt, bool AllowGenericApi, bool ViewOnly);

/// <summary>配置頁讀取結果</summary>
/// <param name="Effective">目前生效的配置（已含自訂覆蓋）</param>
/// <param name="Baseline">appsettings / 環境變數的預設配置（還原預設後的樣子）</param>
/// <param name="IsCustomized">是否已有自訂配置（資料庫）</param>
/// <param name="ModuleCategories">各外掛模組擁有的分類（唯讀，不在此頁維護，由模組自行配置）</param>
/// <param name="Secrets">各儲存目標的機密是否已由環境變數 / claudesettings.json 設定</param>
public sealed record FileSettingsView(
    FileSettingsDocument Effective,
    FileSettingsDocument Baseline,
    bool IsCustomized,
    DateTimeOffset? UpdatedAtUtc,
    string? UpdatedBy,
    Dictionary<StorageTarget, TargetSecretStatus> Secrets,
    IReadOnlyList<ModuleCategoryView> ModuleCategories);

/// <summary>儲存體連線測試結果</summary>
public sealed record TargetTestResult(bool Success, string Message, long ElapsedMilliseconds);

public sealed record FileSettingChangeLogDto(Guid Id, string Action, string Summary, string ChangedBy, DateTimeOffset ChangedAtUtc);

public interface IFileSettingsService
{
    Task<FileSettingsView> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>驗證並儲存自訂配置，成功後立即生效。變更已有檔案之儲存目標的位置須明確確認（<paramref name="acknowledgeStorageChange"/>）。</summary>
    Task<FileSettingsView> SaveAsync(FileSettingsDocument document, bool acknowledgeStorageChange, CancellationToken cancellationToken = default);

    /// <summary>刪除自訂配置，回到 appsettings 預設</summary>
    Task<FileSettingsView> ResetAsync(CancellationToken cancellationToken = default);

    /// <summary>以候選的儲存目標設定實際讀寫一個探測物件（上傳 → 讀回比對 → 刪除），不儲存任何設定</summary>
    Task<TargetTestResult> TestTargetAsync(StorageTarget target, FileSettingsDocument.TargetSettings settings, CancellationToken cancellationToken = default);

    Task<PagedResult<FileSettingChangeLogDto>> SearchChangeLogsAsync(int pageIndex, int pageSize, CancellationToken cancellationToken = default);
}

/// <summary>
/// 檔案管理配置服務：配置存於 fms.FileSettings（非機密 JSON），優先於 appsettings；
/// 儲存前以與啟動相同的驗證器檢查，儲存後透過 <see cref="FileSettingsRuntime"/> 即時生效，並留下異動紀錄。
/// </summary>
public sealed class FileSettingsService(
    FMSDbContext dbContext,
    FileSettingsRuntime runtime,
    IOptionsMonitor<FileManagementOptions> options,
    IHostEnvironment environment,
    ICurrentUserService currentUser,
    TimeProvider timeProvider,
    ILoggerFactory loggerFactory,
    ILogger<FileSettingsService> logger) : IFileSettingsService
{
    private const int MaxSummaryLength = 4000;
    private const int MaxDiffLines = 60;

    public async Task<FileSettingsView> GetAsync(CancellationToken cancellationToken = default)
    {
        var row = await dbContext.FileSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == FileSetting.ConfigKey, cancellationToken).ConfigureAwait(false);
        var baseline = runtime.GetBaseline();
        var owned = runtime.ModuleCategories.Codes;

        var secrets = baseline.Targets.ToDictionary(t => t.Key, t => new TargetSecretStatus(
            !string.IsNullOrWhiteSpace(t.Value.S3.AccessKey) && !string.IsNullOrWhiteSpace(t.Value.S3.SecretKey),
            !string.IsNullOrWhiteSpace(t.Value.AzureBlob.ConnectionString)));

        return new FileSettingsView(
            FileSettingsDocument.FromOptions(options.CurrentValue, owned),
            FileSettingsDocument.FromOptions(baseline, owned),
            row is not null,
            row?.UpdatedAtUtc,
            row?.UpdatedBy,
            secrets,
            runtime.ModuleCategories.All.Select(x =>
            {
                var c = options.CurrentValue.Categories.GetValueOrDefault(x.Code) ?? x.Settings;
                return new ModuleCategoryView(x.Code, x.ModuleName, c.Target.ToString(), c.Container, c.AllowedExtensions, c.MaxFileSizeBytes, c.Encrypt, c.AllowGenericApi, c.ViewOnly);
            }).OrderBy(x => x.ModuleName, StringComparer.Ordinal).ThenBy(x => x.Code, StringComparer.Ordinal).ToList());
    }

    public async Task<FileSettingsView> SaveAsync(FileSettingsDocument document, bool acknowledgeStorageChange, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        Normalize(document);

        var owned = runtime.ModuleCategories.Codes;
        var conflict = document.Categories.Keys.FirstOrDefault(owned.Contains);
        if (conflict is not null)
            throw new FileRejectedException($"分類「{conflict}」由外掛模組擁有，請於該模組配置，不可在檔案管理配置維護。", 400);

        var baseline = runtime.GetBaseline();
        var candidate = runtime.GetBaseline();
        runtime.ApplyDocument(document, candidate);
        candidate.Enabled = true; // 檢查用：Enabled = false 時驗證器會略過，配置頁一律以啟用狀態嚴格驗證

        // 1. 與啟動相同的驗證（含各驅動必要欄位、分類引用的儲存目標、數值範圍）
        var validation = new FileManagementOptionsValidator(environment).Validate(null, candidate);
        if (validation.Failed)
            throw new FileRejectedException(string.Join("；", validation.Failures ?? []), 400);

        // 2. 已有檔案的儲存目標不可被悄悄改位置或移除（舊檔案會讀不到）
        var current = FileSettingsDocument.FromOptions(options.CurrentValue, owned);
        await EnsureStorageChangeSafeAsync(current, document, acknowledgeStorageChange, cancellationToken).ConfigureAwait(false);

        // 3. 與預設相同 → 視為還原預設（避免資料庫留下與 appsettings 重複的覆蓋）
        var baselineJson = FileSettingsDocument.FromOptions(baseline, owned).ToJson();
        if (string.Equals(document.ToJson(), baselineJson, StringComparison.Ordinal))
            return await ResetAsync(cancellationToken).ConfigureAwait(false);

        var summary = Diff(current, document);
        if (summary.Length == 0) return await GetAsync(cancellationToken).ConfigureAwait(false);

        var now = timeProvider.GetUtcNow();
        var actor = CurrentActor();
        var row = await dbContext.FileSettings.FirstOrDefaultAsync(x => x.Key == FileSetting.ConfigKey, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new FileSetting { Key = FileSetting.ConfigKey };
            dbContext.FileSettings.Add(row);
        }

        row.Value = document.ToJson();
        row.UpdatedAtUtc = now;
        row.UpdatedBy = actor;
        dbContext.FileSettingChangeLogs.Add(new FileSettingChangeLog { Action = "Update", Summary = summary, ChangedBy = actor, ChangedAtUtc = now });
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        runtime.Apply(document, now);
        logger.LogWarning("[FMS] 檔案管理配置已由 {Actor} 更新並即時生效：{Summary}", actor, summary);
        return await GetAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<FileSettingsView> ResetAsync(CancellationToken cancellationToken = default)
    {
        var row = await dbContext.FileSettings.FirstOrDefaultAsync(x => x.Key == FileSetting.ConfigKey, cancellationToken).ConfigureAwait(false);
        if (row is not null)
        {
            var actor = CurrentActor();
            dbContext.FileSettings.Remove(row);
            dbContext.FileSettingChangeLogs.Add(new FileSettingChangeLog
            {
                Action = "Reset",
                Summary = "還原為 appsettings 預設配置",
                ChangedBy = actor,
                ChangedAtUtc = timeProvider.GetUtcNow()
            });
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogWarning("[FMS] 檔案管理自訂配置已由 {Actor} 還原為預設。", actor);
        }

        runtime.Apply(null, null);
        return await GetAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<TargetTestResult> TestTargetAsync(StorageTarget target, FileSettingsDocument.TargetSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // 以候選設定 + 既有機密建立臨時驅動（不影響生效中的驅動）
        var candidate = runtime.GetBaseline();
        candidate.Targets[target] = FileSettingsDocument.BuildTarget(settings, candidate.Targets.GetValueOrDefault(target));
        candidate.Enabled = true;

        var error = FileManagementOptionsValidator.ValidateTargets(candidate, environment);
        if (error is not null) return new TargetTestResult(false, error, 0);

        var stopwatch = Stopwatch.StartNew();
        IStorageProvider? provider = null;
        var container = candidate.Targets[target].DefaultContainer;
        var key = $"probe/{Guid.NewGuid():N}.bin";
        try
        {
            provider = StorageFactory.CreateProvider(target, candidate.Targets[target], candidate.StreamBufferSize, loggerFactory);

            var payload = RandomNumberGenerator.GetBytes(32);
            await provider.UploadAsync(container, key, new MemoryStream(payload), "application/octet-stream", cancellationToken).ConfigureAwait(false);
            try
            {
                await using var read = await provider.OpenReadAsync(container, key, cancellationToken).ConfigureAwait(false);
                using var copy = new MemoryStream();
                await read.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                if (!copy.ToArray().AsSpan().SequenceEqual(payload))
                    return new TargetTestResult(false, "讀回內容與寫入不一致。", stopwatch.ElapsedMilliseconds);
            }
            finally
            {
                await provider.DeleteAsync(container, key, CancellationToken.None).ConfigureAwait(false);
            }

            return new TargetTestResult(true, $"連線成功：已於 {settings.Provider}（容器 {container}）完成寫入、讀回與刪除探測物件。", stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[FMS] 儲存目標 {Target} 連線測試失敗。", target);
            return new TargetTestResult(false, $"連線失敗：{ex.GetType().Name}：{ex.Message}", stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            (provider as IDisposable)?.Dispose();
        }
    }

    public async Task<PagedResult<FileSettingChangeLogDto>> SearchChangeLogsAsync(int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        pageIndex = Math.Max(pageIndex, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = dbContext.FileSettingChangeLogs.AsNoTracking();
        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await query.OrderByDescending(x => x.ChangedAtUtc)
            .Skip((pageIndex - 1) * pageSize).Take(pageSize)
            .Select(x => new FileSettingChangeLogDto(x.Id, x.Action, x.Summary, x.ChangedBy, x.ChangedAtUtc))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return new PagedResult<FileSettingChangeLogDto>(items, total, pageIndex, pageSize);
    }

    // ===== 輔助 =====

    private static void Normalize(FileSettingsDocument document)
    {
        document.DefaultCategory = (document.DefaultCategory ?? string.Empty).Trim();
        var categories = new Dictionary<string, FileSettingsDocument.CategorySettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, category) in document.Categories ?? [])
        {
            var key = code.Trim();
            if (key.Length == 0) throw new FileRejectedException("分類代碼不可為空白。", 400);
            if (key.Length > 100 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                throw new FileRejectedException($"分類代碼「{key}」僅允許英數、底線、連字號（最多 100 字元）。", 400);
            if (!categories.TryAdd(key, category))
                throw new FileRejectedException($"分類代碼「{key}」重複（不分大小寫）。", 400);

            category.AllowedExtensions = (category.AllowedExtensions ?? [])
                .Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Length > 0)
                .Select(e => e.StartsWith('.') ? e : "." + e).Distinct().ToArray();
        }

        document.Categories = categories;
        document.Targets ??= [];
    }

    private async Task EnsureStorageChangeSafeAsync(FileSettingsDocument current, FileSettingsDocument next, bool acknowledged, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        foreach (var (target, old) in current.Targets)
        {
            var hasFiles = await dbContext.FileMetadatas.AsNoTracking()
                .AnyAsync(x => x.StorageTarget == target && x.PurgedAtUtc == null, cancellationToken).ConfigureAwait(false);
            if (!hasFiles) continue;

            if (!next.Targets.TryGetValue(target, out var updated))
            {
                throw new FileRejectedException($"儲存目標 {target} 已有檔案，不可移除。", 400);
            }

            if (old.Provider != updated.Provider) problems.Add($"{target} 的儲存體種類 {old.Provider} → {updated.Provider}");
            if (!string.Equals(old.RootPath, updated.RootPath, StringComparison.OrdinalIgnoreCase)) problems.Add($"{target} 的根目錄 {old.RootPath} → {updated.RootPath}");
            if (!string.Equals(old.S3.ServiceUrl, updated.S3.ServiceUrl, StringComparison.OrdinalIgnoreCase)) problems.Add($"{target} 的 S3 端點 {old.S3.ServiceUrl} → {updated.S3.ServiceUrl}");
            if (!string.Equals(old.DefaultContainer, updated.DefaultContainer, StringComparison.Ordinal)) problems.Add($"{target} 的預設容器 {old.DefaultContainer} → {updated.DefaultContainer}");
        }

        if (problems.Count > 0 && !acknowledged)
        {
            throw new FileRejectedException(
                $"以下變更會讓既有檔案無法讀取，除非已先搬移實體檔案：{string.Join("；", problems)}。確認後請勾選「我已搬移既有檔案，確認變更」再儲存。", 409);
        }
    }

    /// <summary>以 JSON 攤平比對，列出「欄位：舊值 → 新值」</summary>
    internal static string Diff(FileSettingsDocument before, FileSettingsDocument after)
    {
        var a = Flatten(before);
        var b = Flatten(after);
        var lines = new List<string>();

        foreach (var key in a.Keys.Union(b.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            a.TryGetValue(key, out var oldValue);
            b.TryGetValue(key, out var newValue);
            if (oldValue == newValue) continue;
            lines.Add($"{key}：{oldValue ?? "（無）"} → {newValue ?? "（已移除）"}");
        }

        if (lines.Count > MaxDiffLines)
        {
            var more = lines.Count - MaxDiffLines;
            lines = lines.Take(MaxDiffLines).Append($"…另有 {more} 項異動").ToList();
        }

        var text = string.Join("\n", lines);
        return text.Length <= MaxSummaryLength ? text : text[..(MaxSummaryLength - 1)] + "…";
    }

    private static Dictionary<string, string> Flatten(FileSettingsDocument document)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        Walk(JsonNode.Parse(document.ToJson()), string.Empty, result);
        return result;

        static void Walk(JsonNode? node, string path, Dictionary<string, string> sink)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (name, child) in obj) Walk(child, path.Length == 0 ? name : $"{path}.{name}", sink);
                    break;
                case JsonArray array:
                    sink[path] = string.Join(", ", array.Select(x => x?.ToString()));
                    break;
                case null:
                    sink[path] = "（空）";
                    break;
                default:
                    sink[path] = node.ToJsonString().Trim('"');
                    break;
            }
        }
    }

    private string CurrentActor() => currentUser.UserName ?? currentUser.UserId ?? "system";
}
