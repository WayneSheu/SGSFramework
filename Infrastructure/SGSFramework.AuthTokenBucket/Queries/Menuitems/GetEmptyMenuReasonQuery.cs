namespace SGSFramework.AuthTokenBucket.Queries.Menuitems;

using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>導覽選單為空的原因（僅說明目前登入者自己的狀態，不影響任何權限判斷）</summary>
/// <param name="Code">原因代碼，見 <see cref="EmptyMenuReasonCodes"/></param>
/// <param name="Message">顯示給使用者的說明</param>
public sealed record EmptyMenuReasonDto(string Code, string Message);

/// <summary>導覽選單為空的原因代碼</summary>
public static class EmptyMenuReasonCodes
{
    public const string NoLab = "NO_LAB";
    public const string NoRole = "NO_ROLE";
    public const string AuditNotAssigned = "AUDIT_NOT_ASSIGNED";
    public const string RoleNotInLab = "ROLE_NOT_IN_LAB";
    public const string RoleNotEffective = "ROLE_NOT_EFFECTIVE";
    public const string NoVisiblePage = "NO_VISIBLE_PAGE";
}

/// <summary>查詢目前登入者的導覽選單為何沒有任何項目</summary>
public sealed record GetEmptyMenuReasonQuery : IRequest<Result<EmptyMenuReasonDto>>;

/// <summary>
/// 處理 <see cref="GetEmptyMenuReasonQuery"/>。角色是否生效一律以 <see cref="IRoleEffectivePermissionProvider"/> 為準，
/// 此處僅在沒有任何角色生效時，說明是哪一項條件不成立。
/// </summary>
public sealed class GetEmptyMenuReasonQueryHandler(
    ITokenDbContext dbContext,
    ICurrentUserService currentUserService,
    IUserRuntimeScopeService runtimeScopeService,
    IRoleEffectivePermissionProvider roleProvider,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider) : IRequestHandler<GetEmptyMenuReasonQuery, Result<EmptyMenuReasonDto>>
{
    public async Task<Result<EmptyMenuReasonDto>> Handle(GetEmptyMenuReasonQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var userId = currentUserService.UserId;
        var user = Guid.TryParse(userId, out var userGuid)
            ? await dbContext.Set<ApplicationUser>().AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == userGuid && !u.IsDeleted, cancellationToken).ConfigureAwait(false)
            : null;
        if (userId is null || user is null)
        {
            return Result.Failure<EmptyMenuReasonDto>(Error.NotFound("USER_NOT_FOUND", "找不到目前登入的使用者。"));
        }

        var labs = await runtimeScopeService.GetAccessibleLabsAsync(userId, cancellationToken).ConfigureAwait(false);
        if (labs.Count == 0)
        {
            return Reason(EmptyMenuReasonCodes.NoLab, "您的帳號尚未歸屬任何有效的實驗室，請聯絡系統管理員。");
        }

        // 與權限計算一致：未指定或無權存取的實驗室，以主要實驗室計算
        var requestedLabId = GetRequestedLabId();
        var lab = labs.FirstOrDefault(l => l.TenantLabId == requestedLabId) ?? labs.FirstOrDefault(l => l.IsPrimary) ?? labs[0];

        var permissions = await runtimeScopeService.GetUserPermissionsAsync(userId, lab.TenantLabId, cancellationToken).ConfigureAwait(false);
        var effectiveRoleIds = await roleProvider.GetEffectiveRoleIdsAsync(user, lab.TenantLabId, cancellationToken).ConfigureAwait(false);
        if (permissions.Any() || effectiveRoleIds.Count > 0)
        {
            return Reason(EmptyMenuReasonCodes.NoVisiblePage, $"您在「{lab.LabName}」的權限沒有對應任何可顯示的選單，請聯絡系統管理員。");
        }

        var roles = await (from userRole in dbContext.Set<IdentityUserRole<Guid>>().AsNoTracking()
                           join role in dbContext.Set<ApplicationRole>().AsNoTracking() on userRole.RoleId equals role.Id
                           where userRole.UserId == userGuid && !role.IsDeleted
                           select role).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (roles.Count == 0)
        {
            return Reason(EmptyMenuReasonCodes.NoRole, "您的帳號尚未指派任何角色，請聯絡系統管理員。");
        }

        // 角色本身正常、僅因稽核指派或適用實驗室而未生效者，才以該條件說明
        var now = timeProvider.GetUtcNow();
        var usable = roles.Where(r => r.Status is not (RoleStatus.Disabled or RoleStatus.PendingApproval) &&
                                      (r.EffectiveFrom is null || r.EffectiveFrom <= now) &&
                                      (r.EffectiveTo is null || r.EffectiveTo >= now)).ToList();

        if (usable.Find(r => r.RequiresAuditAssignment) is { } auditRole)
        {
            return Reason(EmptyMenuReasonCodes.AuditNotAssigned,
                $"您的角色「{auditRole.Name}」在「{lab.LabName}」沒有有效的稽核指派。請切換至受指派的實驗室，或聯絡管理員建立稽核指派。");
        }

        if (usable.Find(r => r.ScopeType == RoleScopeType.LabScoped) is { } labRole)
        {
            return Reason(EmptyMenuReasonCodes.RoleNotInLab,
                $"您的角色「{labRole.Name}」不適用於「{lab.LabName}」。請切換實驗室，或聯絡管理員設定角色的適用實驗室。");
        }

        return Reason(EmptyMenuReasonCodes.RoleNotEffective, "您的角色目前未生效（已停用、待審核或不在有效期間），請聯絡系統管理員。");
    }

    private static Result<EmptyMenuReasonDto> Reason(string code, string message) =>
        Result.Success(new EmptyMenuReasonDto(code, message));

    /// <summary>目前實驗室：來源與順序同 <see cref="GetUserMenuTreeQueryHandler"/></summary>
    private Guid? GetRequestedLabId()
    {
        var context = httpContextAccessor.HttpContext;
        var value = context?.Request.Headers["X-Lab-Id"].FirstOrDefault()
                    ?? context?.Request.Headers["TenantLabId"].FirstOrDefault()
                    ?? context?.Request.Headers["X-Target-Lab-Id"].FirstOrDefault()
                    ?? context?.User.FindFirst("TenantLabId")?.Value
                    ?? context?.User.FindFirst("lab_id")?.Value;
        return Guid.TryParse(value, out var labId) ? labId : null;
    }
}
