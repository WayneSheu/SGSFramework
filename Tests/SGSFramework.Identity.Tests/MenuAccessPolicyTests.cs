using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Queries.Menuitems;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.AuthTokenBucket.Services.Strategies;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Entities.Modules;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Abstractions.Permissions;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>
/// 選單可見性測試：無權限的使用者不得看到未設定權限鍵值的手動新增頁面
/// </summary>
public sealed class MenuAccessPolicyTests
{
    private const string UserKey = "SYSTEM.USERMANAGEMENT.READ";
    private const string UserRoute = "/sgsframework.system/usermanagement";

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options), ITokenDbContext
    {
        public DbSet<UserRefreshToken> UserRefreshTokens { get; set; } = null!;
        public DbSet<RemediationTicket> RemediationTickets { get; set; } = null!;
        public DbSet<MenuItem> MenuItems { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Ignore<UserRefreshToken>();
            modelBuilder.Ignore<RemediationTicket>();
            modelBuilder.ApplyConfiguration(new ControllerMetadataConfig());
            modelBuilder.ApplyConfiguration(new MenuItemConfiguration());
            modelBuilder.Entity<ModuleMetadata>();
        }
    }

    private static readonly ControllerMetadata UserFunction = Function("UserManagementController", UserKey, UserRoute);
    private static readonly ControllerMetadata PublicFunction = Function("WorkflowTasksController", "", "/sgs.modules.wfl/tasks");

    private static ControllerMetadata Function(string controller, string key, string path) => new()
    {
        Id = Guid.NewGuid(),
        ModuleName = "M",
        ModuleTitle = "M",
        ControllerName = controller,
        ActionName = "Search",
        DisplayName = controller,
        PermissionKey = key,
        Path = path,
        IsActive = true
    };

    private static MenuItem Page(string key, string? route, string? permissionKey = null, Guid? controllerId = null, Guid? parentId = null) => new()
    {
        Id = Guid.NewGuid(),
        Key = key,
        DisplayName = key,
        Route = route,
        PermissionKey = permissionKey,
        ControllerId = controllerId,
        ParentId = parentId,
        ModuleName = "M"
    };

    private static bool CanView(MenuItem item, bool isAdmin = false, params string[] permissions) =>
        new MenuAccessPolicy([UserFunction, PublicFunction], [item])
            .CanView(item, permissions.ToHashSet(StringComparer.OrdinalIgnoreCase), isAdmin);

    [Theory]
    [InlineData(UserRoute)]
    [InlineData("/SGSFramework.System/UserManagement/?tab=1")]
    public void 手動頁面未設權限鍵_沿用相同路由功能的權限(string route)
    {
        var page = Page("CUSTOM.USERS", route);

        CanView(page).Should().BeFalse();
        CanView(page, permissions: UserKey).Should().BeTrue();
    }

    [Fact]
    public void 節點Key即為權限鍵時_依該權限判斷()
    {
        var page = Page(UserKey, "/other");

        CanView(page).Should().BeFalse();
        CanView(page, permissions: UserKey).Should().BeTrue();
    }

    [Fact]
    public void 綁定功能的頁面權限鍵被清空_仍依功能權限判斷()
    {
        var page = Page("X", "/other", controllerId: UserFunction.Id);

        CanView(page).Should().BeFalse();
        CanView(page, permissions: UserKey).Should().BeTrue();
    }

    [Theory]
    [InlineData("/unknown")]
    [InlineData(null)]
    public void 無法推導權限的頁面_僅管理員可見(string? route)
    {
        var page = Page("CUSTOM.UNKNOWN", route);

        CanView(page, permissions: UserKey).Should().BeFalse();
        CanView(page, isAdmin: true).Should().BeTrue();
    }

    [Fact]
    public void 功能明確未要求權限_所有登入者可見()
    {
        CanView(Page("PAG_TASKS", "/sgs.modules.wfl/tasks", controllerId: PublicFunction.Id)).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 兩種選單來源_無權限者僅見公開頁面_且空容器隱藏(bool hasPermission)
    {
        await using var db = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var custom = Page("SEC_CUSTOM", null);
        custom.Type = MenuType.Section;
        var workflow = Page("SEC_WFL", null);
        workflow.Type = MenuType.Section;
        var emptyLabel = Page("LBL_EMPTY", null);
        emptyLabel.Type = MenuType.Label;
        db.AddRange(UserFunction, PublicFunction, custom, workflow, emptyLabel,
            Page("CUSTOM.USERS", UserRoute, parentId: custom.Id),
            Page("PAG_TASKS", "/sgs.modules.wfl/tasks", controllerId: PublicFunction.Id, parentId: workflow.Id));
        await db.SaveChangesAsync();

        string[] permissions = hasPermission ? [UserKey] : [];
        string[] expected = hasPermission ? ["SEC_CUSTOM", "SEC_WFL"] : ["SEC_WFL"];

        var user = Substitute.For<ICurrentUserService>();
        user.UserId.Returns("u1");
        user.GetUserPermissionsAsync(Arg.Any<CancellationToken>()).Returns(new HashSet<string>());
        var scope = Substitute.For<IUserRuntimeScopeService>();
        scope.GetUserPermissionsAsync("u1", Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns(permissions);
        var registry = Substitute.For<IPermissionRegistry>();
        registry.GetAllPermissions().Returns([]);
        var handler = new GetUserMenuTreeQueryHandler(db, user, scope, Substitute.For<IHttpContextAccessor>(), registry,
            new ModuleStatusReader(db), NullLogger<GetUserMenuTreeQueryHandler>.Instance);

        var sidebar = await handler.Handle(new GetUserMenuTreeQuery(), CancellationToken.None);
        var switched = await new DatabaseMenuResolutionStrategy(db, NullLogger<DatabaseMenuResolutionStrategy>.Instance)
            .BuildMenuTreeAsync(permissions, isAdmin: false);

        sidebar.IsSuccess.Should().BeTrue();
        sidebar.Value.Select(n => n.Key).Should().BeEquivalentTo(expected);
        switched.Select(s => s.Name).Should().BeEquivalentTo(expected);
    }
}
