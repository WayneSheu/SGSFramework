using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Engine;
using SGS.Modules.WFL.Application.Rules;
using SGS.Modules.WFL.Infrastructure.Configurations;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.WFL.Application.Services;

/// <summary>組織簽核設定：部門主管、人員職級、職務代理、核決矩陣，以及簽核人解析預覽</summary>
public sealed class OrgSettingsService(
    WFLDbContext db,
    IUserDirectory users,
    ApproverResolver resolver,
    TimeProvider clock)
{
    public const int MaxProxyDays = 366;

    // ---------------- 部門主管 ----------------

    public async Task<IReadOnlyList<DeptManagerDto>> ListDeptManagersAsync(CancellationToken ct) =>
        await db.DeptManagers.AsNoTracking().OrderBy(m => m.OrganizationId)
            .Select(m => new DeptManagerDto(m.Id, m.OrganizationId, m.ManagerUserId, m.ManagerName, m.UpdatedAtUtc ?? m.CreatedAtUtc))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<Result<DeptManagerDto>> SaveDeptManagerAsync(SaveDeptManagerRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        if (request.OrganizationId <= 0) return Result.Failure<DeptManagerDto>(Error.Validation("organizationId", "請選擇組織。"));
        if (!await users.IsActiveUserAsync(request.ManagerUserId, ct).ConfigureAwait(false))
            return Result.Failure<DeptManagerDto>(Error.Validation("managerUserId", "主管帳號不存在或已停用。"));

        var names = await users.GetDisplayNamesAsync([request.ManagerUserId], ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var entity = await db.DeptManagers.FirstOrDefaultAsync(m => m.OrganizationId == request.OrganizationId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            entity = new DeptManager { Id = Guid.NewGuid(), OrganizationId = request.OrganizationId, CreatedBy = actor.Name, CreatedAtUtc = now };
            db.DeptManagers.Add(entity);
        }
        else
        {
            entity.UpdatedBy = actor.Name;
            entity.UpdatedAtUtc = now;
        }

        entity.ManagerUserId = request.ManagerUserId;
        entity.ManagerName = names.GetValueOrDefault(request.ManagerUserId);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new DeptManagerDto(entity.Id, entity.OrganizationId, entity.ManagerUserId, entity.ManagerName, entity.UpdatedAtUtc ?? entity.CreatedAtUtc);
    }

    public async Task<Result<bool>> DeleteDeptManagerAsync(Guid id, CancellationToken ct)
    {
        var deleted = await db.DeptManagers.Where(m => m.Id == id).ExecuteDeleteCompatAsync(db, ct).ConfigureAwait(false);
        return deleted ? Result.Success(true) : Result.Failure<bool>(Error.NotFound("WFL.NOT_FOUND", "找不到資料。"));
    }

    // ---------------- 人員職級 ----------------

    public async Task<IReadOnlyList<UserJobLevelDto>> ListJobLevelsAsync(CancellationToken ct) =>
        await db.UserJobLevels.AsNoTracking().OrderByDescending(j => j.JobLevel).ThenBy(j => j.UserName)
            .Select(j => new UserJobLevelDto(j.UserId, j.UserName, j.JobLevel))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<Result<UserJobLevelDto>> SaveJobLevelAsync(SaveUserJobLevelRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        if (request.JobLevel is < 0 or > 100) return Result.Failure<UserJobLevelDto>(Error.Validation("jobLevel", "職級需介於 0～100。"));
        if (!await users.IsActiveUserAsync(request.UserId, ct).ConfigureAwait(false))
            return Result.Failure<UserJobLevelDto>(Error.Validation("userId", "人員帳號不存在或已停用。"));

        var names = await users.GetDisplayNamesAsync([request.UserId], ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var entity = await db.UserJobLevels.FirstOrDefaultAsync(j => j.UserId == request.UserId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            entity = new UserJobLevel { UserId = request.UserId, CreatedBy = actor.Name, CreatedAtUtc = now };
            db.UserJobLevels.Add(entity);
        }
        else
        {
            entity.UpdatedBy = actor.Name;
            entity.UpdatedAtUtc = now;
        }

        entity.JobLevel = request.JobLevel;
        entity.UserName = names.GetValueOrDefault(request.UserId);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new UserJobLevelDto(entity.UserId, entity.UserName, entity.JobLevel);
    }

    public async Task<Result<bool>> DeleteJobLevelAsync(string userId, CancellationToken ct)
    {
        var deleted = await db.UserJobLevels.Where(j => j.UserId == userId).ExecuteDeleteCompatAsync(db, ct).ConfigureAwait(false);
        return deleted ? Result.Success(true) : Result.Failure<bool>(Error.NotFound("WFL.NOT_FOUND", "找不到資料。"));
    }

    // ---------------- 職務代理 ----------------

    public async Task<WflPage<UserProxyDto>> SearchProxiesAsync(ProxySearchRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 200);
        var now = clock.GetUtcNow();

        var q = db.UserProxies.AsNoTracking();
        // 非管理者只能看到與自己相關的代理（本人請假、或擔任他人代理）
        if (request.MineOnly || !actor.IsWorkflowAdmin) q = q.Where(p => p.PrincipalUserId == actor.UserId || p.ProxyUserId == actor.UserId);
        if (!string.IsNullOrWhiteSpace(request.UserId)) q = q.Where(p => p.PrincipalUserId == request.UserId || p.ProxyUserId == request.UserId);
        if (request.EffectiveOnly) q = q.Where(p => p.IsActive && p.StartAtUtc <= now && p.EndAtUtc > now);

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q.OrderByDescending(p => p.StartAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct).ConfigureAwait(false);
        return new WflPage<UserProxyDto>(rows.Select(p => ToDto(p, now)).ToList(), total, page, size);
    }

    /// <summary>新增 / 修改代理：一般使用者只能設定自己（Principal = 本人）；管理者可替任何人設定</summary>
    public async Task<Result<UserProxyDto>> SaveProxyAsync(Guid? id, SaveUserProxyRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);

        var principal = string.IsNullOrWhiteSpace(request.PrincipalUserId) ? actor.UserId : request.PrincipalUserId.Trim();
        if (!actor.IsWorkflowAdmin && !string.Equals(principal, actor.UserId, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<UserProxyDto>(Error.Forbidden("WFL.PROXY_FORBIDDEN", "只能設定自己的職務代理。"));
        if (string.Equals(principal, request.ProxyUserId, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<UserProxyDto>(Error.Validation("proxyUserId", "代理人不可為本人。"));
        if (request.EndAtUtc <= request.StartAtUtc) return Result.Failure<UserProxyDto>(Error.Validation("endAtUtc", "結束時間必須晚於開始時間。"));
        if ((request.EndAtUtc - request.StartAtUtc).TotalDays > MaxProxyDays) return Result.Failure<UserProxyDto>(Error.Validation("endAtUtc", $"代理期間不可超過 {MaxProxyDays} 天。"));
        if (request.Reason is { Length: > 500 }) return Result.Failure<UserProxyDto>(Error.Validation("reason", "原因不可超過 500 字。"));
        var scope = string.IsNullOrWhiteSpace(request.ScopeModule) ? ProxyChainResolver.AllModules : request.ScopeModule.Trim().ToUpperInvariant();
        if (scope.Length > WflFieldLimits.Module) return Result.Failure<UserProxyDto>(Error.Validation("scopeModule", "代理範圍代碼過長。"));
        if (!await users.IsActiveUserAsync(request.ProxyUserId, ct).ConfigureAwait(false))
            return Result.Failure<UserProxyDto>(Error.Validation("proxyUserId", "代理人帳號不存在或已停用。"));

        UserProxy? entity;
        var now = clock.GetUtcNow();
        if (id is { } existingId)
        {
            entity = await db.UserProxies.FirstOrDefaultAsync(p => p.Id == existingId, ct).ConfigureAwait(false);
            if (entity is null) return Result.Failure<UserProxyDto>(Error.NotFound("WFL.NOT_FOUND", "找不到代理設定。"));
            if (!actor.IsWorkflowAdmin && !string.Equals(entity.PrincipalUserId, actor.UserId, StringComparison.OrdinalIgnoreCase))
                return Result.Failure<UserProxyDto>(Error.Forbidden("WFL.PROXY_FORBIDDEN", "只能修改自己的職務代理。"));
            entity.UpdatedBy = actor.Name;
            entity.UpdatedAtUtc = now;
        }
        else
        {
            entity = new UserProxy { Id = Guid.NewGuid(), CreatedBy = actor.Name, CreatedAtUtc = now };
            db.UserProxies.Add(entity);
        }

        var names = await users.GetDisplayNamesAsync([principal, request.ProxyUserId], ct).ConfigureAwait(false);
        entity.PrincipalUserId = principal;
        entity.PrincipalName = names.GetValueOrDefault(principal);
        entity.ProxyUserId = request.ProxyUserId;
        entity.ProxyName = names.GetValueOrDefault(request.ProxyUserId);
        entity.ScopeModule = scope;
        entity.StartAtUtc = request.StartAtUtc;
        entity.EndAtUtc = request.EndAtUtc;
        entity.IsActive = request.IsActive;
        entity.Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(entity, now);
    }

    public async Task<Result<bool>> DeleteProxyAsync(Guid id, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var entity = await db.UserProxies.FirstOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false);
        if (entity is null) return Result.Failure<bool>(Error.NotFound("WFL.NOT_FOUND", "找不到代理設定。"));
        if (!actor.IsWorkflowAdmin && !string.Equals(entity.PrincipalUserId, actor.UserId, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<bool>(Error.Forbidden("WFL.PROXY_FORBIDDEN", "只能刪除自己的職務代理。"));
        db.UserProxies.Remove(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success(true);
    }

    private static UserProxyDto ToDto(UserProxy p, DateTimeOffset now) => new(
        p.Id, p.PrincipalUserId, p.PrincipalName, p.ProxyUserId, p.ProxyName, p.ScopeModule, p.StartAtUtc, p.EndAtUtc, p.IsActive, p.Reason,
        p.IsActive && p.StartAtUtc <= now && now < p.EndAtUtc);

    // ---------------- 核決矩陣 ----------------

    public async Task<IReadOnlyList<ApprovalMatrixDto>> ListMatrixAsync(CancellationToken ct) =>
        await db.ApprovalMatrix.AsNoTracking().OrderBy(r => r.BusinessType).ThenBy(r => r.OrganizationId).ThenBy(r => r.MinAmount)
            .Select(r => new ApprovalMatrixDto(r.Id, r.BusinessType, r.OrganizationId, r.MinAmount, r.MaxAmount, r.RequiredJobLevel, r.Description))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<Result<ApprovalMatrixDto>> SaveMatrixAsync(Guid? id, SaveApprovalMatrixRequest request, WflActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var type = request.BusinessType?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(type) || type.Length > WflFieldLimits.Module) return Result.Failure<ApprovalMatrixDto>(Error.Validation("businessType", "單據類型不可空白。"));
        if (request.MinAmount < 0 || (request.MaxAmount is { } max && max <= request.MinAmount))
            return Result.Failure<ApprovalMatrixDto>(Error.Validation("maxAmount", "金額區間不正確（上限須大於下限）。"));
        if (request.RequiredJobLevel is < 0 or > 100) return Result.Failure<ApprovalMatrixDto>(Error.Validation("requiredJobLevel", "職級需介於 0～100。"));

        // 同一單據類型 + 部門的金額區間不可重疊
        var overlapping = await db.ApprovalMatrix.AsNoTracking()
            .Where(r => r.BusinessType == type && r.OrganizationId == request.OrganizationId && (id == null || r.Id != id))
            .Where(r => (r.MaxAmount == null || request.MinAmount < r.MaxAmount) && (request.MaxAmount == null || r.MinAmount < request.MaxAmount))
            .AnyAsync(ct).ConfigureAwait(false);
        if (overlapping) return Result.Failure<ApprovalMatrixDto>(Error.Conflict("WFL.MATRIX_OVERLAP", "同一單據類型與部門的金額區間與既有規則重疊。"));

        var now = clock.GetUtcNow();
        ApprovalMatrixRule? entity;
        if (id is { } existingId)
        {
            entity = await db.ApprovalMatrix.FirstOrDefaultAsync(r => r.Id == existingId, ct).ConfigureAwait(false);
            if (entity is null) return Result.Failure<ApprovalMatrixDto>(Error.NotFound("WFL.NOT_FOUND", "找不到核決規則。"));
            entity.UpdatedBy = actor.Name;
            entity.UpdatedAtUtc = now;
        }
        else
        {
            entity = new ApprovalMatrixRule { Id = Guid.NewGuid(), CreatedBy = actor.Name, CreatedAtUtc = now };
            db.ApprovalMatrix.Add(entity);
        }

        entity.BusinessType = type;
        entity.OrganizationId = request.OrganizationId;
        entity.MinAmount = request.MinAmount;
        entity.MaxAmount = request.MaxAmount;
        entity.RequiredJobLevel = request.RequiredJobLevel;
        entity.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new ApprovalMatrixDto(entity.Id, entity.BusinessType, entity.OrganizationId, entity.MinAmount, entity.MaxAmount, entity.RequiredJobLevel, entity.Description);
    }

    public async Task<Result<bool>> DeleteMatrixAsync(Guid id, CancellationToken ct)
    {
        var deleted = await db.ApprovalMatrix.Where(r => r.Id == id).ExecuteDeleteCompatAsync(db, ct).ConfigureAwait(false);
        return deleted ? Result.Success(true) : Result.Failure<bool>(Error.NotFound("WFL.NOT_FOUND", "找不到核決規則。"));
    }

    // ---------------- 解析預覽 ----------------

    public async Task<Result<ResolvePreviewDto>> PreviewAsync(ResolvePreviewRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        WorkflowNode? node;
        try
        {
            node = JsonSerializer.Deserialize<WorkflowNode>(request.NodeJson, WorkflowModel.JsonOptions);
        }
        catch (JsonException ex)
        {
            return Result.Failure<ResolvePreviewDto>(Error.Validation("nodeJson", $"節點格式錯誤：{ex.Message}"));
        }

        if (node is null || node.Type != NodeType.Approval) return Result.Failure<ResolvePreviewDto>(Error.Validation("nodeJson", "請提供簽核關卡節點。"));
        var variables = JsonSerializer.SerializeToNode(request.Variables ?? [], WorkflowModel.JsonOptions) ?? new JsonObject();
        var resolution = await resolver.ResolveAsync(node, new ResolveContext(request.InitiatorUserId, request.BusinessModule ?? "ALL", variables), ct).ConfigureAwait(false);
        var names = await users.GetDisplayNamesAsync(resolution.Approvers.SelectMany(a => a.ProxyUserId is null ? [a.UserId] : new[] { a.UserId, a.ProxyUserId }), ct).ConfigureAwait(false);
        return new ResolvePreviewDto(
            resolution.Approvers.Select(a => new ResolvedApproverDto(a.UserId, names.GetValueOrDefault(a.UserId), a.ProxyUserId,
                a.ProxyUserId is null ? null : names.GetValueOrDefault(a.ProxyUserId))).ToList(),
            resolution.Warnings);
    }
}

internal static class WflQueryableExtensions
{
    /// <summary>載入後刪除（不用 ExecuteDelete：要經過 SaveChanges 才會留下資料異動稽核）</summary>
    public static async Task<bool> ExecuteDeleteCompatAsync<T>(this IQueryable<T> query, WFLDbContext db, CancellationToken ct) where T : class
    {
        var rows = await query.ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0) return false;
        db.RemoveRange(rows);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }
}
