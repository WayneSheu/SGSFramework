using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.FMS.Application.Auditing;
using SGS.Modules.FMS.Infrastructure.Dbcontexts;
using SGS.Modules.FMS.Infrastructure.Entities;
using SGS.Modules.FMS.Infrastructure.Options;
using SGS.Modules.FMS.Infrastructure.Storage;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.FMS.Application.Services;

/// <summary>儲存體上有、資料庫沒有的物件（孤兒）</summary>
public sealed record OrphanObjectSample(string Key, long Size, DateTimeOffset LastModifiedUtc);

/// <summary>資料庫有紀錄、儲存體卻找不到實體的檔案（遺失）</summary>
public sealed record MissingFileSample(Guid FileId, string OriginalFileName, string Category, string StoredKey);

/// <param name="DbFiles">資料庫中尚未清除實體的檔案數（含虛擬刪除、等待清除者）</param>
/// <param name="StoredObjects">本次列舉到的儲存體物件數</param>
/// <param name="OrphanCount">已超過寬限時間且資料庫無對應紀錄的物件數</param>
/// <param name="RecentUnknown">資料庫尚無紀錄、但仍在寬限時間內的物件數（可能是上傳進行中，不算孤兒）</param>
/// <param name="Truncated">物件數超過掃描上限，結果僅涵蓋部分物件；此時不判定遺失檔案</param>
/// <param name="Error">此容器無法掃描的原因（儲存目標未設定、連線失敗等）</param>
public sealed record StorageContainerReport(
    StorageTarget Target,
    string Container,
    long DbFiles,
    long DbBytes,
    long StoredObjects,
    long StoredBytes,
    int OrphanCount,
    long OrphanBytes,
    int RecentUnknown,
    int MissingCount,
    bool Truncated,
    string? Error,
    IReadOnlyList<OrphanObjectSample> OrphanSamples,
    IReadOnlyList<MissingFileSample> MissingSamples);

public sealed record StorageScanResult(IReadOnlyList<StorageContainerReport> Containers, int GraceMinutes, int MaxObjects, DateTimeOffset ScannedAtUtc, long ElapsedMilliseconds);

/// <param name="DryRun">僅試算，不刪除</param>
/// <param name="Found">符合條件的孤兒物件數（受 MaxDelete 限制前）</param>
/// <param name="Deleted">實際刪除（DryRun 時為預計刪除）數</param>
public sealed record OrphanCleanResult(StorageTarget Target, string Container, bool DryRun, int Found, int Deleted, long DeletedBytes, int Failed, bool Truncated, DateTimeOffset CompletedAtUtc);

/// <summary>
/// 儲存體一致性維護：比對資料庫中繼資料與儲存體實際物件，找出孤兒（儲存體多出）與遺失（資料庫有、儲存體沒有），
/// 並可清除孤兒。清除為不可復原的實體刪除，只刪除「超過寬限時間且逐筆確認資料庫無紀錄」的物件。
/// </summary>
public interface IStorageConsistencyService
{
    Task<StorageScanResult> ScanAsync(StorageTarget? target, int maxObjects, int graceMinutes, CancellationToken cancellationToken = default);

    Task<OrphanCleanResult> CleanOrphansAsync(StorageTarget target, string container, int graceMinutes, int maxDelete, bool dryRun, CancellationToken cancellationToken = default);
}

public sealed class StorageConsistencyService(
    FMSDbContext dbContext,
    IStorageFactory storageFactory,
    IOptionsMonitor<FileManagementOptions> options,
    IFileAccessAuditor auditor,
    TimeProvider timeProvider,
    ILogger<StorageConsistencyService> logger) : IStorageConsistencyService
{
    public const int MinGraceMinutes = 10;
    public const int DefaultMaxObjects = 20000;
    private const int KeyChunk = 500;
    private const int SampleLimit = 20;

    public async Task<StorageScanResult> ScanAsync(StorageTarget? target, int maxObjects, int graceMinutes, CancellationToken cancellationToken = default)
    {
        EnsureEnabled();
        maxObjects = Math.Clamp(maxObjects, 100, 200000);
        graceMinutes = Math.Max(graceMinutes, MinGraceMinutes);

        var stopwatch = Stopwatch.StartNew();
        var reports = new List<StorageContainerReport>();
        foreach (var (t, container) in await KnownContainersAsync(cancellationToken).ConfigureAwait(false))
        {
            if (target is not null && target != t) continue;
            reports.Add(await ScanContainerAsync(t, container, maxObjects, graceMinutes, cancellationToken).ConfigureAwait(false));
        }

        var orphans = reports.Sum(r => r.OrphanCount);
        var missing = reports.Sum(r => r.MissingCount);
        await auditor.RecordAsync(FileAccessActions.StorageMaintenance, true, null, null,
            $"一致性掃描：{reports.Count} 個容器，孤兒 {orphans} 個、遺失 {missing} 個", cancellationToken).ConfigureAwait(false);

        return new StorageScanResult(reports, graceMinutes, maxObjects, timeProvider.GetUtcNow(), stopwatch.ElapsedMilliseconds);
    }

    public async Task<OrphanCleanResult> CleanOrphansAsync(StorageTarget target, string container, int graceMinutes, int maxDelete, bool dryRun, CancellationToken cancellationToken = default)
    {
        EnsureEnabled();
        graceMinutes = Math.Max(graceMinutes, MinGraceMinutes);
        maxDelete = Math.Clamp(maxDelete, 1, 10000);

        // 只允許清除「已知」容器，避免被指定去刪除儲存體上其他系統的物件
        var known = await KnownContainersAsync(cancellationToken).ConfigureAwait(false);
        if (!known.Contains((target, container)))
            throw new FileRejectedException($"容器「{container}」不屬於檔案管理使用的容器，拒絕清除。", 400);

        var provider = storageFactory.GetProvider(target);
        var cutoff = timeProvider.GetUtcNow().AddMinutes(-graceMinutes);

        int found = 0, deleted = 0, failed = 0;
        long deletedBytes = 0;
        var truncated = false;
        var chunk = new List<StorageObjectInfo>(KeyChunk);

        async Task FlushAsync()
        {
            if (chunk.Count == 0) return;
            var orphans = await FindOrphansAsync(target, container, chunk, cutoff, cancellationToken).ConfigureAwait(false);
            chunk.Clear();
            foreach (var o in orphans)
            {
                found++;
                if (deleted + failed >= maxDelete) { truncated = true; continue; }

                if (dryRun) { deleted++; deletedBytes += o.Size; continue; }
                try
                {
                    await provider.DeleteAsync(container, o.Key, cancellationToken).ConfigureAwait(false);
                    deleted++;
                    deletedBytes += o.Size;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    logger.LogWarning(ex, "[FMS] 清除孤兒物件失敗：{Target}/{Container}/{Key}", target, container, o.Key);
                }
            }
        }

        await foreach (var obj in provider.ListAsync(container, cancellationToken).ConfigureAwait(false))
        {
            chunk.Add(obj);
            if (chunk.Count >= KeyChunk) await FlushAsync().ConfigureAwait(false);
            if (deleted + failed >= maxDelete) { truncated = true; break; }
        }

        await FlushAsync().ConfigureAwait(false);

        var detail = $"{(dryRun ? "試算" : "清除")}孤兒物件 {target}/{container}：符合 {found}、{(dryRun ? "預計刪除" : "已刪除")} {deleted}（{deletedBytes:N0} 位元組）、失敗 {failed}";
        logger.LogWarning("[FMS] {Detail}", detail);
        if (!dryRun) await auditor.RecordAsync(FileAccessActions.StorageMaintenance, failed == 0, null, null, detail, cancellationToken).ConfigureAwait(false);

        return new OrphanCleanResult(target, container, dryRun, found, deleted, deletedBytes, failed, truncated, timeProvider.GetUtcNow());
    }

    // ===== 掃描 =====

    private async Task<StorageContainerReport> ScanContainerAsync(StorageTarget target, string container, int maxObjects, int graceMinutes, CancellationToken cancellationToken)
    {
        var live = dbContext.FileMetadatas.AsNoTracking().Where(f => f.StorageTarget == target && f.ContainerName == container && f.PurgedAtUtc == null);
        var dbFiles = await live.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var dbBytes = await live.SumAsync(f => (long?)f.StoredSize, cancellationToken).ConfigureAwait(false) ?? 0;

        try
        {
            var provider = storageFactory.GetProvider(target);
            var cutoff = timeProvider.GetUtcNow().AddMinutes(-graceMinutes);

            var listed = new HashSet<string>(StringComparer.Ordinal);
            long storedBytes = 0, orphanBytes = 0;
            int orphanCount = 0, recent = 0;
            var truncated = false;
            var samples = new List<OrphanObjectSample>();
            var chunk = new List<StorageObjectInfo>(KeyChunk);

            async Task FlushAsync()
            {
                if (chunk.Count == 0) return;
                var keys = chunk.Select(c => c.Key).ToList();
                var known = await live.Where(f => keys.Contains(f.StoredKey)).Select(f => f.StoredKey).ToListAsync(cancellationToken).ConfigureAwait(false);
                var knownSet = known.ToHashSet(StringComparer.Ordinal);
                foreach (var o in chunk.Where(c => !knownSet.Contains(c.Key)))
                {
                    if (o.LastModifiedUtc > cutoff) { recent++; continue; }

                    orphanCount++;
                    orphanBytes += o.Size;
                    if (samples.Count < SampleLimit) samples.Add(new OrphanObjectSample(o.Key, o.Size, o.LastModifiedUtc));
                }

                chunk.Clear();
            }

            await foreach (var obj in provider.ListAsync(container, cancellationToken).ConfigureAwait(false))
            {
                if (listed.Count >= maxObjects) { truncated = true; break; }

                listed.Add(obj.Key);
                storedBytes += obj.Size;
                chunk.Add(obj);
                if (chunk.Count >= KeyChunk) await FlushAsync().ConfigureAwait(false);
            }

            await FlushAsync().ConfigureAwait(false);

            // 遺失：僅在列舉完整時才能以「資料庫有、儲存體沒有」判定
            var missingCount = 0;
            var missingSamples = new List<MissingFileSample>();
            if (!truncated)
            {
                await foreach (var f in live.Select(x => new { x.Id, x.OriginalFileName, x.Category, x.StoredKey }).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    if (listed.Contains(f.StoredKey)) continue;

                    missingCount++;
                    if (missingSamples.Count < SampleLimit) missingSamples.Add(new MissingFileSample(f.Id, f.OriginalFileName, f.Category, f.StoredKey));
                }
            }

            return new StorageContainerReport(target, container, dbFiles, dbBytes, listed.Count, storedBytes, orphanCount, orphanBytes, recent, missingCount, truncated, null, samples, missingSamples);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "[FMS] 一致性掃描失敗：{Target}/{Container}", target, container);
            return new StorageContainerReport(target, container, dbFiles, dbBytes, 0, 0, 0, 0, 0, 0, false, $"{ex.GetType().Name}：{ex.Message}", [], []);
        }
    }

    private async Task<List<StorageObjectInfo>> FindOrphansAsync(StorageTarget target, string container, List<StorageObjectInfo> chunk, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var keys = chunk.Select(c => c.Key).ToList();
        var known = await dbContext.FileMetadatas.AsNoTracking()
            .Where(f => f.StorageTarget == target && f.ContainerName == container && f.PurgedAtUtc == null && keys.Contains(f.StoredKey))
            .Select(f => f.StoredKey).ToListAsync(cancellationToken).ConfigureAwait(false);
        var knownSet = known.ToHashSet(StringComparer.Ordinal);
        return chunk.Where(c => !knownSet.Contains(c.Key) && c.LastModifiedUtc <= cutoff).ToList();
    }

    /// <summary>檔案管理使用的容器：資料庫中出現過的 ∪ 各分類（含預設）設定的容器</summary>
    private async Task<HashSet<(StorageTarget, string)>> KnownContainersAsync(CancellationToken cancellationToken)
    {
        var result = new HashSet<(StorageTarget, string)>();
        var fromDb = await dbContext.FileMetadatas.AsNoTracking()
            .Select(f => new { f.StorageTarget, f.ContainerName }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var x in fromDb) result.Add((x.StorageTarget, x.ContainerName));

        var settings = options.CurrentValue;
        foreach (var category in settings.Categories.Values)
        {
            var container = string.IsNullOrWhiteSpace(category.Container) ? storageFactory.GetDefaultContainer(category.Target) : category.Container;
            result.Add((category.Target, container));
        }

        return result;
    }

    private void EnsureEnabled()
    {
        if (!options.CurrentValue.Enabled) throw new FileRejectedException("檔案管理功能未啟用（FileManagement:Enabled）。", 503);
    }
}
