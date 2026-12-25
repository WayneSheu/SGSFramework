// ==========================================
// 檔案路徑: src/Infrastructure/SGSFramework.Identity/Services/UserManagementService.cs
// 架構層級: Infrastructure / Service Implementation Layer
// ==========================================

#nullable enable

namespace SGSFramework.Identity.Services;

using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.Notifications;
using SGSFramework.Core.Abstractions.Entities.Base;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Abstractions.Transactions;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Extensions;
using SGSFramework.Core.Paginations;
using SGSFramework.Core.Results;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.DTOs;
using SGSFramework.Identity.DTOs.Users;
using SGSFramework.Core.Abstractions.Identities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// 企業級泛型使用者管理服務實作
/// </summary>
public class UserManagementService<TUser, TRole, TKey> : IUserManagementService<TUser, TRole, TKey>
    where TUser : ApplicationUser, IBaseUser, new()
    where TRole : IdentityRole<TKey>, IRoleEntity, new()
    where TKey : IEquatable<TKey>
{
    private readonly UserManager<TUser> _userManager;
    private readonly RoleManager<TRole> _roleManager;
    private readonly ILogger<UserManagementService<TUser, TRole, TKey>> _logger;
    private readonly IOrganizationIntegrationService _orgIntegrationService;
    private readonly TokenBucketEngine<TUser> _tokenEngine;
    private readonly ISecurityLogger _securityLogger;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRoleAuditService _roleAuditService;
    private readonly IPermissionChangeNotifier _permissionChangeNotifier;
    private readonly IUserMemberScope _memberScope;
    private readonly IMailSender? _mailSender;
    private readonly IConfiguration? _configuration;

    public UserManagementService(
        UserManager<TUser> userManager,
        RoleManager<TRole> roleManager,
        IOrganizationIntegrationService orgIntegrationService,
        ILogger<UserManagementService<TUser, TRole, TKey>> logger,
        TokenBucketEngine<TUser> tokenEngine,
        ISecurityLogger securityLogger,
        IUnitOfWork unitOfWork,
        IRoleAuditService roleAuditService,
        IPermissionChangeNotifier permissionChangeNotifier,
        IUserMemberScope memberScope,
        IMailSender? mailSender = null,
        IConfiguration? configuration = null)
    {
        _mailSender = mailSender;
        _configuration = configuration;
        _memberScope = memberScope ?? throw new ArgumentNullException(nameof(memberScope));
        _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
        _roleManager = roleManager ?? throw new ArgumentNullException(nameof(roleManager));
        _orgIntegrationService = orgIntegrationService ?? throw new ArgumentNullException(nameof(orgIntegrationService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _tokenEngine = tokenEngine ?? throw new ArgumentNullException(nameof(tokenEngine));
        _securityLogger = securityLogger ?? throw new ArgumentNullException(nameof(securityLogger));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _roleAuditService = roleAuditService ?? throw new ArgumentNullException(nameof(roleAuditService));
        _permissionChangeNotifier = permissionChangeNotifier ?? throw new ArgumentNullException(nameof(permissionChangeNotifier));
    }

    /// <inheritdoc />
    public const int MaxUserNameBatch = 200;

    /// <inheritdoc />
    public async Task<Result<List<UserNameDto>>> GetUserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var wanted = userIds.Where(id => id != Guid.Empty).Distinct().Take(MaxUserNameBatch).ToList();
            if (wanted.Count == 0) return Result.Success(new List<UserNameDto>());

            var users = await _userManager.Users
                .AsNoTracking()
                .Where(u => !u.IsDeleted && wanted.Contains(u.Id))
                .Select(u => new UserNameDto { Id = u.Id.ToString(), FullName = u.FullName ?? string.Empty, Username = u.UserName ?? string.Empty })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return Result.Success(users);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "批次查詢使用者名稱時發生例外。");
            return Result.Failure<List<UserNameDto>>(Error.Unexpected("User.GetNames.Exception", "查詢使用者名稱失敗。"));
        }
    }

    public async Task<Result<List<UserDto>>> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var users = await _userManager.Users
                .AsNoTracking()
                .Where(u => !u.IsDeleted)
                .OrderBy(u => u.UserName)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var userDtos = new List<UserDto>(users.Count);

            foreach (var user in users)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var roles = await _userManager.GetRolesAsync(user).ConfigureAwait(false);
                var isLockedOut = await _userManager.IsLockedOutAsync(user).ConfigureAwait(false);

                string userIdStr = user.Id.ToString() ?? string.Empty;
                var accessibleOrgs = await _orgIntegrationService.GetUserAccessibleOrganizationsAsync(userIdStr, cancellationToken).ConfigureAwait(false);

                // 列表僅顯示使用者「主要歸屬」的區域實驗室；未設定主要歸屬者顯示為未指派，不以其他可存取實驗室遞補
                var primaryOrg = accessibleOrgs.FirstOrDefault(o => o.IsPrimary);

                userDtos.Add(new UserDto
                {
                    Id = userIdStr,
                    Username = user.UserName ?? string.Empty,
                    Email = user.Email ?? string.Empty,
                    EmailConfirmed = user.EmailConfirmed,
                    LockoutEnabled = user.LockoutEnabled,
                    EmployeeNo = user.EmployeeNo ?? string.Empty,
                    FullName = user.FullName ?? string.Empty,
                    PrimaryLabId = primaryOrg?.TenantLabId,
                    PrimaryLabCode = primaryOrg?.Code,
                    PrimaryLabName = primaryOrg?.Name,
                    Status = user.Status,

                    IsLockedOut = isLockedOut,
                    LastLoginAt = user.LastLoginAt,
                    Roles = roles.ToList()
                });
            }

            return Result.Success(userDtos);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 查詢使用者列表作業已被取消。");
            return Result.Failure<List<UserDto>>(Error.Validation("User.GetUsers.Cancelled", "查詢使用者列表作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[UserManagementService] 查詢使用者列表時發生系統異常。");
            return Result.Failure<List<UserDto>>(Error.Unexpected("User.GetUsers.Exception", "查詢使用者列表時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<PagedResult<UserDto>>> GetPagedUsersAsync(
        UserQueryParameters queryParameters,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queryParameters);

        try
        {
            var query = _userManager.Users.Where(u => !u.IsDeleted).AsNoTracking();

            // 0. 動態規則（RUL）限縮：例如「全區實驗室管理員」只能看到自己的成員
            query = await _memberScope.ApplyAsync(query, cancellationToken).ConfigureAwait(false);

            // 1. 全域關鍵字搜尋
            if (!string.IsNullOrWhiteSpace(queryParameters.SearchTerm))
            {
                string searchTerm = queryParameters.SearchTerm.Trim();
                query = query.Where(u => (u.UserName != null && u.UserName.Contains(searchTerm)) ||
                                         (u.Email != null && u.Email.Contains(searchTerm)) ||
                                         (u.FullName != null && u.FullName.Contains(searchTerm)) ||
                                         (u.EmployeeNo != null && u.EmployeeNo.Contains(searchTerm)));
            }

            // 2. 進階篩選條件 (FilterCriteria)
            if (queryParameters.Filter is not null)
            {
                var criteria = queryParameters.Filter;

                // 1. 員工編號 (EmployeeNo)
                if (!string.IsNullOrWhiteSpace(criteria.EmployeeNo))
                {
                    string empNo = criteria.EmployeeNo.Trim();
                    query = query.Where(u => u.EmployeeNo != null && u.EmployeeNo.Contains(empNo));
                }

                // 帳號 (對應 UserName)
                if (!string.IsNullOrWhiteSpace(criteria.Username))
                {
                    string userName = criteria.Username.Trim();
                    query = query.Where(u => u.UserName != null && u.UserName.Contains(userName));
                }

                // 2. 姓名 (對應 Fullname)
                if (!string.IsNullOrWhiteSpace(criteria.Fullname))
                {
                    string fullName = criteria.Fullname.Trim();
                    query = query.Where(u => u.FullName != null && u.FullName.Contains(fullName));
                }

                // 3. 實驗室 (對應 Organization.Parent) 與 4. 區域實驗室 (對應 Organization 的 Code)
                if (!string.IsNullOrWhiteSpace(criteria.LaboratoryParent) || !string.IsNullOrWhiteSpace(criteria.RegionalLaboratoryCode))
                {
                    var targetUserIds = await _orgIntegrationService.GetFilteredUserIdsAsync(
                        criteria.LaboratoryParent,
                        criteria.RegionalLaboratoryCode,
                        cancellationToken
                    ).ConfigureAwait(false);

                    query = query.Where(u => targetUserIds.Contains(u.Id));
                }
            }

            int totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);

            var userEntities = await query
                .OrderBy(u => u.UserName)
                .Skip((queryParameters.PageIndex - 1) * queryParameters.PageSize)
                .Take(queryParameters.PageSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var items = new List<UserDto>(userEntities.Count);
            foreach (var u in userEntities)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var roles = await _userManager.GetRolesAsync(u).ConfigureAwait(false);
                var isLockedOut = await _userManager.IsLockedOutAsync(u).ConfigureAwait(false);

                string userIdStr = u.Id.ToString() ?? string.Empty;
                var accessibleOrgs = await _orgIntegrationService.GetUserAccessibleOrganizationsAsync(userIdStr, cancellationToken).ConfigureAwait(false);

                // 與 GetUsersAsync 一致：僅顯示主要歸屬區域實驗室
                var primaryOrg = accessibleOrgs.FirstOrDefault(o => o.IsPrimary);

                items.Add(new UserDto
                {
                    Id = userIdStr,
                    Username = u.UserName ?? string.Empty,
                    Email = u.Email ?? string.Empty,
                    EmailConfirmed = u.EmailConfirmed,
                    LockoutEnabled = u.LockoutEnabled,
                    EmployeeNo = u.EmployeeNo ?? string.Empty,
                    FullName = u.FullName ?? string.Empty,
                    PrimaryLabId = primaryOrg?.TenantLabId,
                    PrimaryLabCode = primaryOrg?.Code,
                    PrimaryLabName = primaryOrg?.Name,
                    Status = u.Status,
                    IsLockedOut = isLockedOut,
                    LastLoginAt = u.LastLoginAt,
                    Roles = roles.ToList()
                });
            }

            var pagedResult = new PagedResult<UserDto>(items, totalCount, queryParameters.PageIndex, queryParameters.PageSize);
            return Result.Success(pagedResult);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "分頁查詢使用者清單時發生例外。");
            return Result.Failure<PagedResult<UserDto>>(Error.Unexpected("User.GetPaged.Exception", "查詢使用者列表時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<UserResponse>> GetUserByIdAsync(
        TKey userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string userIdStr = userId?.ToString() ?? string.Empty;
            var user = await _userManager.FindByIdAsync(userIdStr).ConfigureAwait(false);
            if (user == null || user.IsDeleted || !await _memberScope.CanAccessUserAsync(user.Id is Guid scopedId ? scopedId : Guid.Empty, cancellationToken).ConfigureAwait(false))
            {
                // 不在可維護範圍一律視為不存在，避免洩漏資源是否存在
                return Result.Failure<UserResponse>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            var accessibleOrgs = await _orgIntegrationService.GetUserAccessibleOrganizationsAsync(userIdStr, cancellationToken).ConfigureAwait(false);
            var primaryOrg = accessibleOrgs.FirstOrDefault(o => o.IsPrimary) ?? accessibleOrgs.FirstOrDefault();

            var response = new UserResponse
            {
                Id = user.Id is Guid gId ? gId : (Guid.TryParse(user.Id.ToString(), out var parsedId) ? parsedId : Guid.Empty),
                UserName = user.UserName ?? string.Empty,
                Email = user.Email ?? string.Empty,
                EmailConfirmed = user.EmailConfirmed,
                EmployeeNo = user.EmployeeNo ?? string.Empty,
                FullName = user.FullName ?? string.Empty,
                PrimaryLabId = primaryOrg?.TenantLabId,
                PrimaryLabName = primaryOrg?.Name
            };

            return Result.Success(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "依據 ID 取得使用者詳細資料時發生例外。UserId: {UserId}", userId);
            return Result.Failure<UserResponse>(Error.Unexpected("User.GetById.Exception", "查詢使用者資料時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<UserRoleAssignmentDto>> GetUserRoleAssignmentAsync(
        TKey userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<UserRoleAssignmentDto>(Error.NotFound("User.NotFound", $"找不到識別碼為 '{userId}' 的有效使用者。"));
            }

            var allRoles = await _roleManager.Roles.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            var userRoleNames = await _userManager.GetRolesAsync(user).ConfigureAwait(false);
            var assignedSet = new HashSet<string>(userRoleNames, StringComparer.OrdinalIgnoreCase);

            var roleSelectionItems = allRoles.Select(r => new RoleSelectionItemDto
            {
                RoleId = r.Id?.ToString() ?? string.Empty,
                RoleName = r.Name ?? string.Empty,
                Description = r.Name,
                IsAssigned = r.Name != null && assignedSet.Contains(r.Name)
            }).ToList();

            var result = new UserRoleAssignmentDto
            {
                UserId = user.Id.ToString() ?? string.Empty,
                Username = user.UserName ?? string.Empty,
                Roles = roleSelectionItems
            };

            return Result.Success(result);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 查詢使用者角色狀態作業已被取消。UserId: {UserId}", userId);
            return Result.Failure<UserRoleAssignmentDto>(Error.Validation("User.GetRoleAssignment.Cancelled", "查詢使用者角色狀態作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[UserManagementService] 查詢使用者角色狀態時發生異常。UserId: {UserId}", userId);
            return Result.Failure<UserRoleAssignmentDto>(Error.Unexpected("User.GetRoleAssignment.Exception", "讀取使用者角色設定時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> AssignUserRolesAsync(
        TKey userId,
        AssignUserRolesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (userId is Guid gId && gId == Guid.Empty)
            {
                return Result.Failure<bool>(Error.Validation("User.AssignRoles.InvalidId", "必須提供有效的使用者識別碼。"));
            }

            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            var targetRoles = request.RoleNames ?? new List<string>();

            foreach (var roleName in targetRoles)
            {
                if (!await _roleManager.RoleExistsAsync(roleName).ConfigureAwait(false))
                {
                    return Result.Failure<bool>(Error.Validation("Role.NotFound", $"找不到指定的角色名稱: {roleName}"));
                }
            }

            await using var transaction = await _unitOfWork.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var currentRoles = await _userManager.GetRolesAsync(user).ConfigureAwait(false);

                if (currentRoles.Count > 0)
                {
                    var removeResult = await _userManager.RemoveFromRolesAsync(user, currentRoles).ConfigureAwait(false);
                    if (!removeResult.Succeeded)
                    {
                        await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        string errors = string.Join("; ", removeResult.Errors.Select(e => e.Description));
                        return Result.Failure<bool>(Error.Validation("User.AssignRoles.RemoveFailed", $"移除舊角色失敗: {errors}"));
                    }
                }

                if (targetRoles.Count > 0)
                {
                    var addResult = await _userManager.AddToRolesAsync(user, targetRoles).ConfigureAwait(false);
                    if (!addResult.Succeeded)
                    {
                        await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        string errors = string.Join("; ", addResult.Errors.Select(e => e.Description));
                        return Result.Failure<bool>(Error.Validation("User.AssignRoles.AddFailed", $"指派新角色失敗: {errors}"));
                    }
                }

                await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

                _logger.LogInformation("成功更新使用者角色指派。UserId: {UserId}, Roles: {Roles}", userId, string.Join(", ", targetRoles));
                return Result.Success(true);
            }
            catch (Exception)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 指派使用者角色作業已被取消。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Validation("User.AssignRoles.Cancelled", "指派使用者角色作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[UserManagementService] 指派使用者角色時發生系統異常。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.AssignRoles.Exception", "指派使用者角色時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<TKey>> CreateUserAsync(
        CreateUserRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var user = new TUser
            {
                UserName = request.UserName,
                Email = request.Email,
                EmailConfirmed = true,
                // 【重要修正】在此處補上 FullName 與 EmployeeNo 的對應賦值！
                FullName = request.FullName ?? string.Empty,
                EmployeeNo = request.EmployeeNo ?? string.Empty,
                Status = UserStatus.Active // 使用強型別 Enum 初始狀態
            };

            var result = await _userManager.CreateAsync(user, request.Password).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                string errors = string.Join("; ", result.Errors.Select(e => e.Description));
                _logger.LogWarning("建立使用者失敗: {Errors}", errors);
                return Result.Failure<TKey>(Error.Validation("User.Create.Failed", $"建立使用者失敗: {errors}"));
            }

            TKey newUserId = (TKey)(object)user.Id;
            _logger.LogInformation("成功建立使用者: {UserId} ({UserName})", newUserId, request.UserName);
            return Result.Success(newUserId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "建立使用者時發生例外。UserName: {UserName}", request.UserName);
            return Result.Failure<TKey>(Error.Unexpected("User.Create.Exception", "建立使用者時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<string>> RegisterAsync(
        CreateUserRequest request,
        string clientIp = "127.0.0.1",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var userByName = await _userManager.FindByNameAsync(request.UserName).ConfigureAwait(false);
            if (userByName != null)
            {
                return Result.Failure<string>(Error.Validation("User.Register.UsernameExists", "該帳號名稱已被使用。"));
            }

            var userByEmail = await _userManager.FindByEmailAsync(request.Email).ConfigureAwait(false);
            if (userByEmail != null)
            {
                return Result.Failure<string>(Error.Validation("User.Register.EmailExists", "該電子郵件已被註冊。"));
            }

            var user = new TUser
            {
                UserName = request.UserName,
                Email = request.Email,
                EmailConfirmed = false,
                LockoutEnabled = true,
                // 【重要修正】在此處補上 FullName 與 EmployeeNo 的對應賦值！
                FullName = request.FullName ?? string.Empty,
                EmployeeNo = request.EmployeeNo ?? string.Empty,
                Status = UserStatus.Pending // 註冊預設為待啟用，透過 EnumExtensions 可取得顯示名稱 "待啟用"
            };

            var result = await _userManager.CreateAsync(user, request.Password).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                string errors = string.Join("; ", result.Errors.Select(e => e.Description));
                _logger.LogWarning("使用者註冊失敗: {Errors}", errors);
                return Result.Failure<string>(Error.Validation("User.Register.Failed", $"註冊失敗: {errors}"));
            }

            string emailToken = await _userManager.GenerateEmailConfirmationTokenAsync(user).ConfigureAwait(false);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-USER-REGISTER",
                eventCategory: "UserManagement.Register",
                userId: user.Id.ToString() ?? string.Empty,
                clientIp: clientIp,
                messageTemplate: "使用者註冊成功 (狀態: {StatusText})。帳號: {Username}, Email: {Email}",
                user.Status.GetDisplayName(),
                user.UserName ?? string.Empty,
                user.Email ?? string.Empty
            );

            return Result.Success(emailToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 註冊使用者作業已被取消。");
            return Result.Failure<string>(Error.Validation("User.Register.Cancelled", "註冊作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "註冊作業發生未預期異常。");
            return Result.Failure<string>(Error.Unexpected("User.Register.Exception", "註冊作業處理期間發生未預期錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> ConfirmEmailAsync(
        TKey userId,
        string token,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        try
        {
            var user = await _userManager.FindByIdAsync(userId?.ToString() ?? string.Empty).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            if (user.EmailConfirmed)
            {
                return Result.Success(true);
            }

            var result = await _userManager.ConfirmEmailAsync(user, token).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                string errors = string.Join("; ", result.Errors.Select(e => e.Description));
                _logger.LogWarning("確認電子郵件失敗 {UserId}: {Errors}", userId, errors);
                return Result.Failure<bool>(Error.Validation("User.ConfirmEmail.Failed", $"電子郵件驗證失敗: {errors}"));
            }

            // 驗證成功後自動將狀態切換為 Active (啟用中)
            user.Status = UserStatus.Active;
            await _userManager.UpdateAsync(user).ConfigureAwait(false);

            _logger.LogInformation("成功確認使用者電子郵件並更新狀態為 [{StatusText}]: {UserId}", user.Status.GetDisplayName(), userId);
            return Result.Success(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "確認電子郵件時發生例外。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.ConfirmEmail.Exception", "驗證電子郵件時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<ForgotPasswordResponse>> ForgotPasswordAsync(
        ForgotPasswordRequest request,
        string clientIp = "127.0.0.1",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 不論帳號是否存在 / 可用，一律回覆相同訊息，避免帳號列舉
            var genericResponse = Result.Success(new ForgotPasswordResponse
            {
                Message = "若帳號存在且已完成啟用，重設密碼信件已發送至您的信箱。",
                DebugResetToken = null
            });

            string identifier = (request.Email ?? string.Empty).Trim();
            if (identifier.Length == 0)
            {
                return genericResponse;
            }

            // 帳號或 Email 皆可
            var user = await _userManager.FindByEmailAsync(identifier).ConfigureAwait(false)
                       ?? await _userManager.FindByNameAsync(identifier).ConfigureAwait(false);

            // 一律回覆相同訊息以防帳號列舉，但略過原因必須留在日誌供管理者排查（日誌不寫入 Email / 輸入內容）
            string? skipReason = null;
            if (user == null)
            {
                skipReason = "找不到對應帳號";
            }
            else if (user.IsDeleted)
            {
                skipReason = "帳號已刪除";
            }
            else if (user.Status is UserStatus.Disabled or UserStatus.Pending)
            {
                skipReason = $"帳號狀態為 {user.Status}";
            }
            else if (string.IsNullOrWhiteSpace(user.Email))
            {
                skipReason = "帳號未設定 Email";
            }

            if (skipReason is not null)
            {
                _logger.LogInformation("[ForgotPassword] 未寄送重設密碼信件：{Reason}。UserId: {UserId}", skipReason, user?.Id.ToString() ?? "-");
                return genericResponse;
            }

            // Email 尚未驗證不再擋信：能收到並點擊重設連結即證明信箱屬於本人，重設成功後會一併標記為已驗證
            // （管理者建立的帳號預設為未驗證，且目前沒有其他驗證信流程）
            if (!user!.EmailConfirmed)
            {
                _logger.LogInformation("[ForgotPassword] 帳號 Email 尚未驗證，仍寄送重設信件（重設成功後將標記為已驗證）。UserId: {UserId}", user.Id);
            }

            string resetToken = await _userManager.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false);
            string resetLink = BuildPasswordResetLink(request.ClientOrigin, user.Email!, resetToken);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-FORGOT-PASSWORD-REQUEST",
                eventCategory: "UserManagement.ForgotPassword",
                userId: user.Id.ToString() ?? string.Empty,
                clientIp: clientIp,
                messageTemplate: "使用者申請密碼重設憑證。帳號: {UserName}",
                user.UserName ?? string.Empty
            );

            if (_mailSender is null || string.IsNullOrEmpty(resetLink))
            {
                _logger.LogWarning("[ForgotPassword] 無法寄送重設密碼信件（郵件服務未註冊或未設定前端來源），使用者 {UserId} 需由管理者重設密碼。", user.Id);
                return genericResponse;
            }

            try
            {
                string displayName = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(user.FullName) ? user.UserName ?? string.Empty : user.FullName);
                string safeLink = System.Net.WebUtility.HtmlEncode(resetLink);
                string body =
                    $"<p>{displayName} 您好：</p>" +
                    "<p>我們收到您的密碼重設申請，請點擊下方連結設定新密碼（連結 24 小時內有效，且只能使用一次）：</p>" +
                    $"<p><a href=\"{safeLink}\">重設密碼</a></p>" +
                    "<p>若您並未提出此申請，請忽略本信件，您的密碼不會被變更。</p>";

                await _mailSender.SendAsync(
                    new MailRequest([user.Email!], [], "PhysLIMS 密碼重設通知", body),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 寄送失敗不可洩漏給匿名呼叫端（避免帳號列舉），僅記錄供管理者排查
                _logger.LogError(ex, "[ForgotPassword] 重設密碼信件寄送失敗。UserId: {UserId}", user.Id);
            }

            return genericResponse;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 忘記密碼作業已被取消。");
            return Result.Failure<ForgotPasswordResponse>(Error.Validation("User.ForgotPassword.Cancelled", "忘記密碼作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "忘記密碼服務發生未預期異常。Email: {Email}", request.Email);
            return Result.Failure<ForgotPasswordResponse>(Error.Unexpected("User.ForgotPassword.Exception", "發送重設密碼請求時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> UpdateUserAsync(
        TKey userId,
        UpdateUserRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            user.UserName = request.UserName;
            user.Email = request.Email;

            var result = await _userManager.UpdateAsync(user).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                string errors = string.Join("; ", result.Errors.Select(e => e.Description));
                _logger.LogWarning("更新使用者失敗 {UserId}: {Errors}", userId, errors);
                return Result.Failure<bool>(Error.Validation("User.Update.Failed", $"更新使用者失敗: {errors}"));
            }

            _logger.LogInformation("成功更新使用者: {UserId}", userId);
            return Result.Success(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新使用者時發生例外。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.Update.Exception", "更新使用者時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> ResetPasswordAsync(
        TKey userId,
        ResetPasswordRequest request,
        string clientIp = "127.0.0.1",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (userId is Guid gId && gId == Guid.Empty)
            {
                return Result.Failure<bool>(Error.Validation("User.ResetPassword.InvalidId", "必須提供有效的使用者識別碼。"));
            }

            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            string token = await _userManager.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false);
            var result = await _userManager.ResetPasswordAsync(user, token, request.NewPassword).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                string errors = string.Join("; ", result.Errors.Select(e => e.Description));
                _logger.LogWarning("重設密碼失敗 {UserId}: {Errors}", userId, errors);
                return Result.Failure<bool>(Error.Validation("User.ResetPassword.Failed", $"重設密碼失敗: {errors}"));
            }

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-PASSWORD-RESET",
                eventCategory: "UserManagement.ResetPassword",
                userId: userId.ToString() ?? string.Empty,
                clientIp: clientIp,
                messageTemplate: "管理員重設使用者密碼成功。目標使用者: {TargetUserId}",
                userId.ToString() ?? string.Empty
            );

            _logger.LogInformation("成功重設使用者密碼: {UserId}", userId);
            return Result.Success(true);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 重設密碼作業已被取消。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Validation("User.ResetPassword.Cancelled", "重設密碼作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "重設密碼時發生例外。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.ResetPassword.Exception", "重設密碼時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> ToggleUserStatusAsync(
        TKey userId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            // 同步更新強型別 Enum 狀態與 DisplayName 記錄
            user.Status = isActive ? UserStatus.Active : UserStatus.Disabled;

            var lockoutEnd = isActive ? (DateTimeOffset?)null : DateTimeOffset.MaxValue;
            await _userManager.SetLockoutEnabledAsync(user, !isActive).ConfigureAwait(false);
            var result = await _userManager.SetLockoutEndDateAsync(user, lockoutEnd).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                return Result.Failure<bool>(Error.Validation("User.Status.Failed", "變更使用者狀態失敗。"));
            }

            await _userManager.UpdateAsync(user).ConfigureAwait(false);

            _logger.LogInformation("成功變更使用者狀態: {UserId}, Status: {StatusText} (IsActive: {IsActive})",
                userId, user.Status.GetDisplayName(), isActive);
            return Result.Success(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "變更使用者狀態時發生例外。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.Status.Exception", "變更使用者狀態時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> DeleteUserAsync(
        TKey userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string currentUserId = "sysadmin";
            string clientIp = "127.0.0.1";

            if (string.Equals(currentUserId, userId?.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure<bool>(Error.Validation("User.Delete.Self", "系統禁止管理員執行刪除自身的帳號動作。"));
            }

            var user = await _userManager.FindByIdAsync(userId?.ToString() ?? string.Empty).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 '{userId}' 的有效使用者。"));
            }

            if (user.IsSystemAdmin ||
                string.Equals(user.UserName, "admin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(user.UserName, "superadmin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(user.UserName, "administrator", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(user.UserName, "superuser", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(user.UserName, "sys", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(user.UserName, "sysadmin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(user.UserName, "system", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(user.UserName, "systemadmin", StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure<bool>(Error.Validation("User.Delete.SystemAccountRestricted", "系統內建核心帳號受到保護，禁止刪除。"));
            }

            string originalUserName = user.UserName ?? string.Empty;
            string originalEmail = user.Email ?? string.Empty;

            await using var transaction = await _unitOfWork.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string userIdStr = user.Id.ToString() ?? string.Empty;
                string anonymizedTag = userIdStr.Length >= 8 ? userIdStr[..8] : userIdStr;

                user.IsDeleted = true;
                user.DeletedAt = DateTimeOffset.UtcNow;
                user.DeletedBy = currentUserId;
                user.Status = UserStatus.Disabled; // 刪除時狀態轉為停用

                user.UserName = $"deleted_user_{anonymizedTag}";
                user.NormalizedUserName = $"DELETED_USER_{anonymizedTag.ToUpperInvariant()}";
                user.Email = $"deleted_{anonymizedTag}@anonymized.local";
                user.NormalizedEmail = $"DELETED_{anonymizedTag.ToUpperInvariant()}@ANONYMIZED.LOCAL";
                user.PhoneNumber = null;
                user.EmailConfirmed = false;
                user.PhoneNumberConfirmed = false;
                user.TwoFactorEnabled = false;
                user.LockoutEnd = DateTimeOffset.MaxValue;

                var currentRoles = await _userManager.GetRolesAsync(user).ConfigureAwait(false);
                if (currentRoles.Count > 0)
                {
                    var removeRoleResult = await _userManager.RemoveFromRolesAsync(user, currentRoles).ConfigureAwait(false);
                    if (!removeRoleResult.Succeeded)
                    {
                        await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        string roleErrors = string.Join("; ", removeRoleResult.Errors.Select(e => e.Description));
                        return Result.Failure<bool>(Error.Validation("User.Delete.RemoveRoleFailed", $"刪除使用者失敗: {roleErrors}"));
                    }
                }

                var updateResult = await _userManager.UpdateAsync(user).ConfigureAwait(false);
                if (!updateResult.Succeeded)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    string updateErrors = string.Join("; ", updateResult.Errors.Select(e => e.Description));
                    return Result.Failure<bool>(Error.Validation("User.Delete.UpdateFailed", $"刪除使用者失敗: {updateErrors}"));
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

                // 離職 / 刪除：已解除所有角色指派，於各角色歷程留下紀錄並清除權限快取
                foreach (var roleName in currentRoles)
                {
                    var removedRole = await _roleManager.FindByNameAsync(roleName).ConfigureAwait(false);
                    if (removedRole is null) continue;
                    await _roleAuditService.RecordAsync(
                        Guid.TryParse(removedRole.Id?.ToString(), out var rid) ? rid : Guid.Empty, roleName,
                        RoleAuditActions.MembersRemoved, $"使用者 {originalUserName} 帳號刪除，自動解除角色指派", 1,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                await _permissionChangeNotifier.NotifyUsersAsync([userIdStr], "user-deleted", cancellationToken).ConfigureAwait(false);

                await _tokenEngine.EmergencyFreezeAsync(userIdStr, "使用者帳號已執行軟刪除與個資抹除，全面作廢憑證。").ConfigureAwait(false);
                await _tokenEngine.CompleteRemediationAsync(userIdStr).ConfigureAwait(false);

                _securityLogger.LogSecurity(
                    eventCode: "SEC-200-USER-DELETED",
                    eventCategory: "UserManagement.DeleteUser",
                    userId: currentUserId,
                    clientIp: clientIp,
                    messageTemplate: "管理員 [{AdminId}] 軟刪除並匿名化使用者帳號。目標識別碼: {TargetUserId}, 狀態: {StatusText}, 原帳號: {OriginalUserName}",
                    currentUserId,
                    userIdStr,
                    user.Status.GetDisplayName(),
                    originalUserName
                );

                return Result.Success(true);
            }
            catch (Exception)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 軟刪除使用者作業已被取消。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Validation("User.Delete.Cancelled", "刪除使用者作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[UserManagementService] 軟刪除使用者時發生系統異常。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.Delete.Exception", "執行刪除使用者作業時發生系統異常。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> ChangePasswordAsync(
        TKey userId,
        ChangePasswordRequest request,
        string clientIp = "127.0.0.1",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (userId is Guid gId && gId == Guid.Empty)
            {
                return Result.Failure<bool>(Error.Validation("User.ChangePassword.InvalidId", "必須提供有效的使用者識別碼。"));
            }

            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            if (string.IsNullOrEmpty(request.CurrentPassword) || string.IsNullOrEmpty(request.NewPassword))
            {
                return Result.Failure<bool>(Error.Validation("User.ChangePassword.InvalidRequest", "目前密碼與新密碼皆為必填。"));
            }

            if (string.Equals(request.CurrentPassword, request.NewPassword, StringComparison.Ordinal))
            {
                return Result.Failure<bool>(Error.Validation("User.ChangePassword.SameAsCurrent", "新密碼不可與目前密碼相同。"));
            }

            var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                string errors = string.Join("; ", result.Errors.Select(e => e.Description));

                _securityLogger.LogSecurity(
                    eventCode: "SEC-400-PASSWORD-CHANGE-FAILED",
                    eventCategory: "UserManagement.ChangePassword",
                    userId: userId.ToString() ?? string.Empty,
                    clientIp: clientIp,
                    messageTemplate: "使用者線上變更密碼失敗。用戶識別碼: {UserId}, 原因: {Errors}",
                    userId.ToString() ?? string.Empty,
                    errors
                );

                return Result.Failure<bool>(Error.Validation("User.ChangePassword.Failed", $"變更密碼失敗: {errors}"));
            }

            await _tokenEngine.EmergencyFreezeAsync(user.Id.ToString() ?? string.Empty, "使用者執行線上變更密碼，強制登出全網所有裝置工作階段。").ConfigureAwait(false);
            await _tokenEngine.CompleteRemediationAsync(user.Id.ToString() ?? string.Empty).ConfigureAwait(false);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-PASSWORD-CHANGED",
                eventCategory: "UserManagement.ChangePassword",
                userId: userId.ToString() ?? string.Empty,
                clientIp: clientIp,
                messageTemplate: "使用者線上變更密碼成功，並已肅清全網 Session。帳號: {Username}",
                user.UserName ?? string.Empty
            );

            _logger.LogInformation("使用者成功變更密碼並重置 Session: {UserId}", userId);
            return Result.Success(true);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 變更密碼作業已被取消。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Validation("User.ChangePassword.Cancelled", "變更密碼作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "變更密碼時發生例外。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.ChangePassword.Exception", "變更密碼時發生內部系統錯誤。"));
        }
    }

    /// <summary>
    /// 組成信件中的重設密碼連結；來源僅接受 CorsSettings:AllowedOrigins 白名單，其餘改用第一個白名單來源。
    /// </summary>
    private string BuildPasswordResetLink(string? clientOrigin, string email, string token)
    {
        var allowed = (_configuration?.GetSection("CorsSettings:AllowedOrigins").Get<string[]>() ?? [])
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Select(o => o.Trim().TrimEnd('/'))
            .ToList();

        string? origin = null;
        if (!string.IsNullOrWhiteSpace(clientOrigin))
        {
            string candidate = clientOrigin.Trim().TrimEnd('/');
            origin = allowed.FirstOrDefault(a => string.Equals(a, candidate, StringComparison.OrdinalIgnoreCase));
        }

        origin ??= allowed.FirstOrDefault(a => a.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) ?? allowed.FirstOrDefault();
        if (origin is null)
        {
            return string.Empty;
        }

        return $"{origin}/reset-password?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
    }

    /// <inheritdoc />
    public async Task<Result<bool>> ResetPasswordWithTokenAsync(
        ResetPasswordRequest request,
        string clientIp = "127.0.0.1",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        const string InvalidLinkMessage = "重設連結無效或已過期，請重新申請忘記密碼。";

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.NewPassword))
            {
                return Result.Failure<bool>(Error.Validation("User.ResetPassword.InvalidRequest", "Email、重設記號與新密碼皆為必填。"));
            }

            var user = await _userManager.FindByEmailAsync(request.Email.Trim()).ConfigureAwait(false);
            if (user == null || user.IsDeleted || user.Status == UserStatus.Disabled)
            {
                return Result.Failure<bool>(Error.Validation("User.ResetPassword.InvalidToken", InvalidLinkMessage));
            }

            var result = await _userManager.ResetPasswordAsync(user, request.Token, request.NewPassword).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                bool tokenInvalid = result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken));
                string errors = string.Join("; ", result.Errors.Select(e => e.Description));

                _securityLogger.LogSecurity(
                    eventCode: "SEC-400-PASSWORD-RESET-FAILED",
                    eventCategory: "UserManagement.ResetPasswordByToken",
                    userId: user.Id.ToString() ?? string.Empty,
                    clientIp: clientIp,
                    messageTemplate: "使用者以重設記號重設密碼失敗。帳號: {UserName}, 記號無效: {TokenInvalid}",
                    user.UserName ?? string.Empty,
                    tokenInvalid
                );

                return tokenInvalid
                    ? Result.Failure<bool>(Error.Validation("User.ResetPassword.InvalidToken", InvalidLinkMessage))
                    : Result.Failure<bool>(Error.Validation("User.ResetPassword.Failed", $"重設密碼失敗: {errors}"));
            }

            // 密碼重設成功：歸零失敗次數；僅在非管理者鎖定（Status=Locked）時解除登入失敗鎖定
            await _userManager.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
            if (user.Status != UserStatus.Locked)
            {
                await _userManager.SetLockoutEndDateAsync(user, null).ConfigureAwait(false);
            }

            // 使用者已用寄到該信箱的連結完成重設，等同證明信箱屬於本人：補標 Email 已驗證
            if (!user.EmailConfirmed)
            {
                user.EmailConfirmed = true;
                var confirmResult = await _userManager.UpdateAsync(user).ConfigureAwait(false);
                if (confirmResult.Succeeded)
                {
                    _logger.LogInformation("[ResetPassword] 已因重設連結驗證成功而標記 Email 為已驗證。UserId: {UserId}", user.Id);
                }
                else
                {
                    // 不影響密碼重設結果，僅記錄
                    _logger.LogWarning("[ResetPassword] 標記 Email 已驗證失敗：{Errors}。UserId: {UserId}",
                        string.Join("; ", confirmResult.Errors.Select(e => e.Code)), user.Id);
                }
            }

            string userIdStr = user.Id.ToString() ?? string.Empty;
            await _tokenEngine.EmergencyFreezeAsync(userIdStr, "使用者透過忘記密碼重設密碼，強制登出全網所有裝置工作階段。").ConfigureAwait(false);
            await _tokenEngine.CompleteRemediationAsync(userIdStr).ConfigureAwait(false);

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-PASSWORD-RESET-BY-TOKEN",
                eventCategory: "UserManagement.ResetPasswordByToken",
                userId: userIdStr,
                clientIp: clientIp,
                messageTemplate: "使用者透過忘記密碼流程重設密碼成功，並已肅清全網 Session。帳號: {UserName}",
                user.UserName ?? string.Empty
            );

            return Result.Success(true);
        }
        catch (OperationCanceledException)
        {
            return Result.Failure<bool>(Error.Validation("User.ResetPassword.Cancelled", "重設密碼作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "以記號重設密碼時發生例外。");
            return Result.Failure<bool>(Error.Unexpected("User.ResetPassword.Exception", "重設密碼時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> UnlockUserAsync(
        TKey userId,
        string? actorId = null,
        string? reason = null,
        string? clientIp = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            if (user.Status is UserStatus.Disabled or UserStatus.Pending)
            {
                return Result.Failure<bool>(Error.Validation("User.Unlock.NotApplicable",
                    $"帳號目前為「{user.Status.GetDisplayName()}」，無法解鎖；請使用「變更帳號狀態」啟用。"));
            }

            bool lockedOut = await _userManager.IsLockedOutAsync(user).ConfigureAwait(false);
            if (!lockedOut && user.Status != UserStatus.Locked)
            {
                return Result.Failure<bool>(Error.Validation("User.Unlock.NotLocked", "此帳號目前未被鎖定。"));
            }

            var oldStatus = user.Status;
            if (user.Status == UserStatus.Locked)
            {
                user.Status = UserStatus.Active;
            }

            await _userManager.SetLockoutEndDateAsync(user, null).ConfigureAwait(false);
            await _userManager.ResetAccessFailedCountAsync(user).ConfigureAwait(false);

            var updateResult = await _userManager.UpdateAsync(user).ConfigureAwait(false);
            if (!updateResult.Succeeded)
            {
                string errors = string.Join("; ", updateResult.Errors.Select(e => e.Description));
                _logger.LogWarning("解鎖使用者失敗 {UserId}: {Errors}", userId, errors);
                return Result.Failure<bool>(Error.Validation("User.Unlock.Failed", $"解鎖使用者失敗: {errors}"));
            }

            string userIdStr = user.Id.ToString() ?? string.Empty;

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-USER-UNLOCKED",
                eventCategory: "UserManagement.Unlock",
                userId: actorId ?? string.Empty,
                clientIp: clientIp ?? string.Empty,
                messageTemplate: "管理員 [{AdminId}] 解鎖使用者。目標: {TargetUserName} ({TargetUserId}), 原狀態: {OldStatus}, 登入失敗鎖定: {LockedOut}, 原因: {Reason}",
                actorId ?? string.Empty,
                user.UserName ?? string.Empty,
                userIdStr,
                oldStatus.GetDisplayName(),
                lockedOut,
                string.IsNullOrWhiteSpace(reason) ? "（未填寫）" : reason.Trim()
            );

            return Result.Success(true);
        }
        catch (OperationCanceledException)
        {
            return Result.Failure<bool>(Error.Validation("User.Unlock.Cancelled", "解鎖作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "解鎖使用者時發生例外。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.Unlock.Exception", "解鎖使用者時發生內部系統錯誤。"));
        }
    }

    /// <inheritdoc />
    public async Task<Result<bool>> UpdateUserStatusAsync(
        TKey userId,
        int status,
        string? actorId = null,
        string? reason = null,
        string? clientIp = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var user = await _userManager.FindByIdAsync(userId.ToString()!).ConfigureAwait(false);
            if (user == null || user.IsDeleted)
            {
                return Result.Failure<bool>(Error.NotFound("User.NotFound", $"找不到識別碼為 {userId} 的使用者。"));
            }

            if (!Enum.IsDefined(typeof(UserStatus), status))
            {
                return Result.Failure<bool>(Error.Validation("User.Status.Invalid", "無效的使用者狀態數值。"));
            }

            var newStatus = (UserStatus)status;
            var oldStatus = user.Status;
            bool blocksAccess = newStatus is UserStatus.Disabled or UserStatus.Locked;

            // 系統管理員帳號不可停用 / 鎖定，避免全系統失去管理入口
            if (user.IsSystemAdmin && newStatus != UserStatus.Active)
            {
                return Result.Failure<bool>(Error.Validation("User.Status.SystemAdminRestricted", "系統管理員帳號受到保護，僅能維持啟用狀態。"));
            }

            user.Status = newStatus;

            if (blocksAccess)
            {
                await _userManager.SetLockoutEnabledAsync(user, true).ConfigureAwait(false);
                await _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue).ConfigureAwait(false);
            }
            else if (newStatus == UserStatus.Active)
            {
                // 啟用 = 一併解除登入失敗鎖定並歸零失敗次數
                await _userManager.SetLockoutEndDateAsync(user, null).ConfigureAwait(false);
                await _userManager.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
            }
            // 必須呼叫 UpdateAsync 將變更寫入資料庫！
            var updateResult = await _userManager.UpdateAsync(user).ConfigureAwait(false);
            if (!updateResult.Succeeded)
            {
                string errors = string.Join("; ", updateResult.Errors.Select(e => e.Description));
                _logger.LogWarning("更新使用者狀態失敗 {UserId}: {Errors}", userId, errors);
                return Result.Failure<bool>(Error.Validation("User.Status.Failed", $"變更使用者狀態失敗: {errors}"));
            }

            string userIdStr = user.Id.ToString() ?? string.Empty;

            // 停用 / 鎖定：立即作廢所有裝置的憑證並通知前端，強制登出
            if (blocksAccess)
            {
                await _permissionChangeNotifier.NotifyUsersAsync([userIdStr], "user-status-changed", cancellationToken).ConfigureAwait(false);
                await _tokenEngine.EmergencyFreezeAsync(userIdStr, $"帳號狀態變更為「{newStatus.GetDisplayName()}」，全面作廢憑證。").ConfigureAwait(false);
                await _tokenEngine.CompleteRemediationAsync(userIdStr).ConfigureAwait(false);
            }

            _securityLogger.LogSecurity(
                eventCode: "SEC-200-USER-STATUS-CHANGED",
                eventCategory: "UserManagement.UpdateStatus",
                userId: actorId ?? string.Empty,
                clientIp: clientIp ?? string.Empty,
                messageTemplate: "管理員 [{AdminId}] 變更使用者狀態。目標: {TargetUserName} ({TargetUserId}), {OldStatus} → {NewStatus}, 原因: {Reason}",
                actorId ?? string.Empty,
                user.UserName ?? string.Empty,
                userIdStr,
                oldStatus.GetDisplayName(),
                newStatus.GetDisplayName(),
                string.IsNullOrWhiteSpace(reason) ? "（未填寫）" : reason.Trim()
            );

            _logger.LogInformation("成功更新使用者狀態: {UserId}, Status: {StatusText} ({StatusCode})",
                userId, newStatus.GetDisplayName(), (int)newStatus);
            return Result.Success(true);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[UserManagementService] 更新使用者狀態作業已被取消。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Validation("User.Status.Cancelled", "更新使用者狀態作業已取消。"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更新使用者狀態時發生例外。UserId: {UserId}", userId);
            return Result.Failure<bool>(Error.Unexpected("User.Status.Exception", "變更使用者狀態時發生內部系統錯誤。"));
        }
    }
}

/// <summary>
/// 相容具體型別的服務實作包裝
/// </summary>
public sealed class UserManagementService : UserManagementService<ApplicationUser, ApplicationRole, Guid>, IUserManagementService
{
    public UserManagementService(
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager,
        IOrganizationIntegrationService orgIntegrationService,
        ILogger<UserManagementService<ApplicationUser, ApplicationRole, Guid>> logger,
        TokenBucketEngine<ApplicationUser> tokenEngine,
        ISecurityLogger securityLogger,
        IUnitOfWork unitOfWork,
        IRoleAuditService roleAuditService,
        IPermissionChangeNotifier permissionChangeNotifier,
        IUserMemberScope memberScope,
        IMailSender? mailSender = null,
        IConfiguration? configuration = null)
        : base(userManager, roleManager, orgIntegrationService, logger, tokenEngine, securityLogger, unitOfWork, roleAuditService, permissionChangeNotifier, memberScope, mailSender, configuration)
    {
    }
}