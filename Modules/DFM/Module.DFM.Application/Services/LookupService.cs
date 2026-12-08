using Microsoft.EntityFrameworkCore;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Rules;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>選項清單（dfm.lookup 資料來源）維護。</summary>
public sealed class LookupService(DFMDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<LookupListDto>> ListListsAsync(CancellationToken ct)
    {
        // 先以匿名型別彙總並依群組鍵排序（SQL Server 可轉譯），具名 DTO 於記憶體中建立；
        // 若在 DTO 建構後才 OrderBy，EF Core 無法轉譯（InMemory 測試不會發現）。
        var rows = await db.LookupItems.AsNoTracking()
            .GroupBy(x => x.ListCode)
            .Select(g => new { ListCode = g.Key, Total = g.Count(), Enabled = g.Count(x => x.IsEnabled) })
            .OrderBy(x => x.ListCode)
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(r => new LookupListDto(r.ListCode, r.Total, r.Enabled)).ToList();
    }

    public async Task<IReadOnlyList<LookupItemDto>> ListItemsAsync(string listCode, CancellationToken ct) =>
        await db.LookupItems.AsNoTracking()
            .Where(x => x.ListCode == listCode)
            .OrderBy(x => x.ParentValue).ThenBy(x => x.SortOrder).ThenBy(x => x.Value)
            .Select(x => new LookupItemDto(x.Id, x.ListCode, x.ParentValue, x.Value, x.Label, x.SortOrder, x.IsEnabled))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<Result<LookupItemDto>> SaveAsync(Guid? id, LookupItemInput input, DfmActor actor, CancellationToken ct)
    {
        var listCode = input.ListCode?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!DfmRules.IsValidListCode(listCode))
            return Result.Failure<LookupItemDto>(DfmErrors.Validation("清單代碼需為小寫英文開頭，可含小寫英數字、底線、點與連字號，最多 50 字。"));
        if (string.IsNullOrWhiteSpace(input.Value) || string.IsNullOrWhiteSpace(input.Label))
            return Result.Failure<LookupItemDto>(DfmErrors.Validation("選項值與顯示文字不可空白。"));

        var value = input.Value.Trim();
        var parent = string.IsNullOrWhiteSpace(input.ParentValue) ? null : input.ParentValue.Trim();
        if (await db.LookupItems.AnyAsync(x => x.ListCode == listCode && x.ParentValue == parent && x.Value == value && x.Id != id, ct).ConfigureAwait(false))
            return Result.Failure<LookupItemDto>(Error.Conflict("DFM.LOOKUP_DUPLICATE", "同一清單、同一上層下的選項值不可重複。"));

        var now = clock.GetUtcNow();
        FormLookupItem? item;
        if (id is { } existing)
        {
            item = await db.LookupItems.FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false);
            if (item is null) return Result.Failure<LookupItemDto>(Error.NotFound("DFM.LOOKUP_NOT_FOUND", "選項不存在。"));
            item.UpdatedBy = actor.UserName;
            item.UpdatedAtUtc = now;
        }
        else
        {
            item = new FormLookupItem { CreatedBy = actor.UserName, CreatedAtUtc = now };
            db.LookupItems.Add(item);
        }
        item.ListCode = listCode;
        item.ParentValue = parent;
        item.Value = value;
        item.Label = input.Label.Trim();
        item.SortOrder = input.SortOrder;
        item.IsEnabled = input.IsEnabled;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(new LookupItemDto(item.Id, item.ListCode, item.ParentValue, item.Value, item.Label, item.SortOrder, item.IsEnabled));
    }

    /// <summary>刪除選項（歷史填寫紀錄仍以 *_label 快照顯示原文字）。</summary>
    public async Task<Result<bool>> DeleteAsync(Guid id, CancellationToken ct)
    {
        var item = await db.LookupItems.FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (item is null) return Result.Failure<bool>(Error.NotFound("DFM.LOOKUP_NOT_FOUND", "選項不存在。"));
        db.LookupItems.Remove(item);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(true);
    }
}
