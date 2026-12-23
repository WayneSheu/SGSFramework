using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Controllers.V1;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Menus;
using SGSFramework.Core.Abstractions.Permissions;
using SGSFramework.Core.Abstractions.Permissions.Repositories;
using SGSFramework.Core.Controllers.Services;
using SGSFramework.Core.DTOs;
using SGSFramework.Core.Services;
using Xunit;
using ZiggyCreatures.Caching.Fusion;

namespace SGSFramework.Identity.Tests;

/// <summary>組織管理模組卸載後，登入不可因此失敗</summary>
public sealed class LoginWithoutOrgModuleTests
{
    [Fact]
    public async Task 未安裝組織模組_系統管理員取得預設實驗室_且可依上層分組()
    {
        var admin = new ApplicationUser { Id = Guid.NewGuid(), UserName = "admin" };
        var users = Substitute.For<UserManager<ApplicationUser>>(
            Substitute.For<IUserStore<ApplicationUser>>(), null, null, null, null, null, null, null, null);
        users.FindByIdAsync(admin.Id.ToString()).Returns(admin);
        users.IsInRoleAsync(admin, "SuperAdmin").Returns(true);

        var service = new UserRuntimeScopeService(
            NullOrganizationIntegrationService.Instance, Substitute.For<IFusionCache>(), NullLogger<UserRuntimeScopeService>.Instance,
            users, Substitute.For<IDynamicControllerRepository<ControllerMetadata>>(), Substitute.For<IMenuStrategyFactory>(),
            Substitute.For<IPermissionRegistry>(), Substitute.For<IUserPermissionRepository>(),
            Substitute.For<IRoleEffectivePermissionProvider>(), Substitute.For<ILabFunctionScopeService>(), Substitute.For<ILabAuditService>());

        var groups = AccessibleLabGroupDto.CreateGroupedList(await service.GetAccessibleLabsAsync(admin.Id.ToString()));

        var group = groups.Should().ContainSingle().Subject;
        group.ParentLabId.Should().NotBeNull("前端以上層識別碼選取群組");
        group.Labs.Should().ContainSingle(l => l.IsPrimary);
    }

    [Fact]
    public void 登入控制器不直接相依外掛模組() =>
        typeof(AuthController).Assembly.GetReferencedAssemblies()
            .Should().NotContain(a => a.Name!.StartsWith("SGS.Modules.", StringComparison.Ordinal), "外掛模組可被卸載");
}
