using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Paginations;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>清除未連結上傳的結果摘要（排程記錄於執行紀錄）。</summary>
/// <param name="RetentionHours">保留小時數（0 = 未啟用）</param>
/// <param name="Scanned">掃描到的逾期上傳檔案數</param>
/// <param name="Orphans">其中未連結到任何填寫紀錄的孤兒檔案數</param>
/// <param name="Deleted">已自 FMS 刪除的檔案數</param>
/// <param name="Failed">刪除失敗的檔案數（下次排程再試）</param>
public sealed record OrphanUploadPurgeResult(int RetentionHours, int Scanned, int Orphans, int Deleted, int Failed, string Message);

/// <summary>
/// 清除「上傳後從未存入填寫紀錄」的附件 / 簽名：使用者上傳檔案（ReferenceType=DfmUpload）後若放棄填寫，
/// 檔案會一直留在 FMS 佔用儲存空間。超過 <c>Dfm:OrphanUploadRetentionHours</c>（預設 24 小時）仍未連結者，由 SCH 排程呼叫清除。
/// <para>
/// 判斷依據是 DFM 自己的連結表 <c>FormSubmissionFiles</c>：FMS 的 ReferenceType 在連結後不會改變，所以不能只看 FMS。
/// 刪除為 FMS 虛擬刪除（實體檔由 FMS 保留期排程再清），且與「存檔時驗證歸屬」互斥：已刪除的檔案不再通過歸屬驗證，
/// 所以保留時間要大於使用者合理的填寫時間（草稿跨日仍可續填，因此預設 24 小時）。
/// </para>
/// 單次最多掃描 <see cref="ScanLimit"/> 筆、刪除 <see cref="DeleteLimit"/> 筆，其餘下次處理。FMS 未安裝時略過（不算失敗）。
/// </summary>
public sealed class OrphanUploadService(
    DFMDbContext db,
    IServiceProvider services,
    IOptionsMonitor<DfmOptions> options,
    TimeProvider clock,
    ILogger<OrphanUploadService> logger)
{
    public const int MaxRetentionHours = 24 * 365;
    public const int PageSize = 200;
    public const int ScanLimit = 2000;
    public const int DeleteLimit = 500;

    public async Task<OrphanUploadPurgeResult> PurgeAsync(CancellationToken ct)
    {
        var hours = Math.Clamp(options.CurrentValue.OrphanUploadRetentionHours, 0, MaxRetentionHours);
        if (hours == 0)
        {
            return new OrphanUploadPurgeResult(0, 0, 0, 0, 0, "未設定保留時數（Dfm:OrphanUploadRetentionHours = 0），不自動清除未連結上傳。");
        }

        if (services.GetService<IFileManagementService>() is not { } files)
        {
            return new OrphanUploadPurgeResult(hours, 0, 0, 0, 0, "檔案管理模組未安裝或未啟用，略過清除。");
        }

        var cutoff = clock.GetUtcNow().AddHours(-hours);

        // 先完整掃描候選清單再刪除：刪除會改變分頁內容，邊掃邊刪會漏掉檔案
        var candidates = new List<Guid>();
        var pageIndex = 1;
        while (candidates.Count < ScanLimit)
        {
            ct.ThrowIfCancellationRequested();
            var page = await files.SearchAsync(new FileQueryRequest
            {
                PageIndex = pageIndex,
                PageSize = PageSize,
                Filter = new FileQueryFilter { ReferenceType = DfmFileService.UploadReferenceType, EndTimestamp = cutoff },
                Sorts = [new SortCriteria { SortBy = "CreatedAtUtc", Direction = SortDirection.Ascending }],
            }, FileAccessScope.Internal, ct).ConfigureAwait(false);

            // 只處理 DFM 自己的分類，避免日後其他模組沿用同一 ReferenceType 時被誤刪
            candidates.AddRange(page.Items
                .Where(f => !f.IsDeleted && IsDfmCategory(f.Category))
                .Select(f => f.Id));

            if (page.Items.Count < PageSize) break;
            pageIndex++;
        }

        var scanned = candidates.Count;
        var linked = new HashSet<Guid>();
        foreach (var chunk in candidates.Chunk(500))
        {
            var ids = chunk.ToList();
            var found = await db.SubmissionFiles.AsNoTracking().Where(l => ids.Contains(l.FileId))
                .Select(l => l.FileId).ToListAsync(ct).ConfigureAwait(false);
            linked.UnionWith(found);
        }

        var orphans = candidates.Where(id => !linked.Contains(id)).ToList();
        var deleted = 0;
        var failed = 0;
        foreach (var id in orphans.Take(DeleteLimit))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // 回傳 false＝FMS 已不存在或早已刪除：目的已達成，視為成功
                await files.DeleteAsync(id, FileAccessScope.Internal, ct).ConfigureAwait(false);
                deleted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                logger.LogWarning(ex, "[DFM] 清除未連結上傳 {FileId} 失敗，下次排程再試。", id);
            }
        }

        var message = $"保留 {hours} 小時：掃描逾期上傳 {scanned} 筆，未連結 {orphans.Count} 筆，已刪除 {deleted} 筆" +
                      (failed > 0 ? $"，失敗 {failed} 筆（下次再試）" : string.Empty) +
                      (orphans.Count > DeleteLimit || scanned >= ScanLimit ? $"；單次上限（掃描 {ScanLimit}／刪除 {DeleteLimit}），其餘下次處理" : string.Empty) + "。";
        logger.LogInformation("[DFM] 未連結上傳清除：{Message}", message);
        return new OrphanUploadPurgeResult(hours, scanned, orphans.Count, deleted, failed, message);
    }

    private static bool IsDfmCategory(string category) =>
        string.Equals(category, DfmFileService.AttachmentCategory, StringComparison.OrdinalIgnoreCase)
        || string.Equals(category, DfmFileService.SignatureCategory, StringComparison.OrdinalIgnoreCase);
}
