using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.AGW.Infrastructure.Dbcontexts;
using SGS.Modules.AGW.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.AGW.Application.Services;

/// <summary>預算與本月用量。</summary>
public sealed record BudgetDto(Guid Id, BudgetScope Scope, string ScopeKey, string DisplayName, long? MonthlyTokenLimit, decimal? MonthlyCostLimit,
    int? RequestsPerMinute, int? TokensPerMinute, BudgetAction Action, bool IsActive, long UsedTokens, decimal UsedCost, string RowVersion);

/// <summary>建立或更新預算；更新時 <see cref="RowVersion"/> 必填，範圍與鍵值不可變更。</summary>
public sealed record BudgetSaveRequest
{
    [EnumDataType(typeof(BudgetScope))]
    public BudgetScope Scope { get; init; }

    [Required, StringLength(64, MinimumLength = 1)]
    public string ScopeKey { get; init; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 1)]
    public string DisplayName { get; init; } = string.Empty;

    [Range(1, long.MaxValue)]
    public long? MonthlyTokenLimit { get; init; }

    [Range(0.000001, 100_000_000)]
    public decimal? MonthlyCostLimit { get; init; }

    [Range(1, 100_000)]
    public int? RequestsPerMinute { get; init; }

    [Range(1, int.MaxValue)]
    public int? TokensPerMinute { get; init; }

    [EnumDataType(typeof(BudgetAction))]
    public BudgetAction Action { get; init; }

    public bool IsActive { get; init; } = true;

    [StringLength(64)]
    public string? RowVersion { get; init; }
}

/// <summary>預算維護；異動由資料異動稽核自動記錄。生效時間最長為一個校正週期（預設 60 秒）。</summary>
public sealed class BudgetService(AGWDbContext db, TimeProvider time)
{
    public const int MaxBudgets = 500;

    public async Task<IReadOnlyList<BudgetDto>> ListAsync(CancellationToken ct = default)
    {
        var budgets = await db.Budgets.AsNoTracking().OrderBy(b => b.Scope).ThenBy(b => b.DisplayName).Take(MaxBudgets).ToListAsync(ct).ConfigureAwait(false);
        var (totals, _) = await UsageTotals.QueryAsync(db, BudgetLedger.MonthStart(time.GetUtcNow()), ct).ConfigureAwait(false);
        var used = totals.ToDictionary(t => (t.Scope, t.ScopeKey));
        return budgets.Select(b => Map(b, used.GetValueOrDefault((b.Scope, b.ScopeKey.Trim().ToUpperInvariant())))).ToList();
    }

    public async Task<Result<BudgetDto>> CreateAsync(BudgetSaveRequest request, string actor, CancellationToken ct = default)
    {
        if (Validate(request) is { } invalid) return invalid;
        var key = request.ScopeKey.Trim();
        if (await db.Budgets.AnyAsync(b => b.Scope == request.Scope && b.ScopeKey == key, ct).ConfigureAwait(false)) return Duplicate;
        if (await db.Budgets.CountAsync(ct).ConfigureAwait(false) >= MaxBudgets)
            return Error.Conflict("AGW.BUDGET_LIMIT", $"預算最多 {MaxBudgets} 筆，請先刪除不再使用的預算。");

        var entity = new AiBudget { Id = Guid.CreateVersion7(), Scope = request.Scope, ScopeKey = key, CreatedBy = actor, CreatedAtUtc = time.GetUtcNow() };
        Apply(entity, request);
        db.Budgets.Add(entity);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // 兩人同時建立同一範圍時由唯一索引擋下
            db.Entry(entity).State = EntityState.Detached;
            if (await db.Budgets.AnyAsync(b => b.Scope == request.Scope && b.ScopeKey == key, ct).ConfigureAwait(false)) return Duplicate;
            throw;
        }
        return Map(entity, null);
    }

    public async Task<Result<BudgetDto>> UpdateAsync(Guid id, BudgetSaveRequest request, string actor, CancellationToken ct = default)
    {
        if (Validate(request) is { } invalid) return invalid;
        if (ParseVersion(request.RowVersion) is not { } version) return Error.Validation("AGW.ROW_VERSION", "缺少或無效的版本資訊，請重新整理後再試。");
        var entity = await db.Budgets.FirstOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return NotFound;
        if (entity.Scope != request.Scope || !string.Equals(entity.ScopeKey, request.ScopeKey.Trim(), StringComparison.OrdinalIgnoreCase))
            return Error.Validation("AGW.SCOPE_IMMUTABLE", "預算的範圍與對象不可變更，請另外建立。");

        db.Entry(entity).Property(b => b.RowVersion).OriginalValue = version;
        Apply(entity, request);
        entity.UpdatedBy = actor;
        entity.UpdatedAtUtc = time.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Stale;
        }
        return Map(entity, null);
    }

    public async Task<Result> DeleteAsync(Guid id, string? rowVersion, CancellationToken ct = default)
    {
        if (ParseVersion(rowVersion) is not { } version) return Result.Failure(Error.Validation("AGW.ROW_VERSION", "缺少或無效的版本資訊，請重新整理後再試。"));
        var entity = await db.Budgets.FirstOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure(NotFound);
        db.Entry(entity).Property(b => b.RowVersion).OriginalValue = version;
        db.Budgets.Remove(entity);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(Stale);
        }
        return Result.Success();
    }

    private static Error Duplicate => Error.Conflict("AGW.BUDGET_EXISTS", "此對象已有預算，請直接修改。");
    private static Error NotFound => Error.NotFound("AGW.BUDGET_NOT_FOUND", "找不到預算，可能已被刪除。");
    private static Error Stale => Error.Conflict("AGW.BUDGET_STALE", "預算已被其他人修改，請重新整理後再試。");

    private static Error? Validate(BudgetSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ScopeKey) || string.IsNullOrWhiteSpace(request.DisplayName))
            return Error.Validation("AGW.REQUIRED", "對象與顯示名稱為必填。");
        if (request.Scope != BudgetScope.Module && !Guid.TryParse(request.ScopeKey, out _))
            return Error.Validation("AGW.SCOPE_KEY", "實驗室與專案的對象必須是識別碼（GUID）。");
        return request is { MonthlyTokenLimit: null, MonthlyCostLimit: null, RequestsPerMinute: null, TokensPerMinute: null }
            ? Error.Validation("AGW.NO_LIMIT", "請至少設定一項上限。")
            : null;
    }

    private static void Apply(AiBudget entity, BudgetSaveRequest request)
    {
        entity.DisplayName = request.DisplayName.Trim();
        entity.MonthlyTokenLimit = request.MonthlyTokenLimit;
        entity.MonthlyCostLimit = request.MonthlyCostLimit;
        entity.RequestsPerMinute = request.RequestsPerMinute;
        entity.TokensPerMinute = request.TokensPerMinute;
        entity.Action = request.Action;
        entity.IsActive = request.IsActive;
    }

    private static BudgetDto Map(AiBudget b, UsageTotal? used) => new(b.Id, b.Scope, b.ScopeKey, b.DisplayName, b.MonthlyTokenLimit, b.MonthlyCostLimit,
        b.RequestsPerMinute, b.TokensPerMinute, b.Action, b.IsActive, used?.Tokens ?? 0, used?.Cost ?? 0, Convert.ToBase64String(b.RowVersion));

    private static byte[]? ParseVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64) return null;
        var buffer = new byte[48];
        return Convert.TryFromBase64String(value, buffer, out var n) && n > 0 ? buffer[..n] : null;
    }
}
