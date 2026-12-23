using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Commands.MenuItems;
using SGSFramework.AuthTokenBucket.Models;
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

/// <summary>Blazor 專用路由：Vue 相容（未提供即保留、Route 不變）、各查詢一致、不影響可見性</summary>
public sealed class MenuBlazorRouteTests
{
    private const string VueRoute = "/user-management";
    private const string BlazorRoute = "/sgsframework.system/usermanagement";
    private const string Key = "SYSTEM.USERMANAGEMENT.READ";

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

    private static TestDbContext NewDb() => new(new DbContextOptionsBuilder<TestDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<(MenuItem Section, MenuItem Page)> SeedAsync(TestDbContext db, string? blazorRoute, Action<MenuItem>? configure = null)
    {
        var section = new MenuItem { Id = Guid.NewGuid(), Key = "SEC", DisplayName = "系統管理", Type = MenuType.Section, ModuleName = "System" };
        var page = new MenuItem
        {
            Id = Guid.NewGuid(), Key = "PAGE", DisplayName = "使用者管理", Type = MenuType.Page, ModuleName = "System",
            ParentId = section.Id, Route = VueRoute, BlazorRoute = blazorRoute, PermissionKey = Key, Icon = string.Empty
        };
        configure?.Invoke(page);
        db.AddRange(section, page);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (section, page);
    }

    private static UpdateMenuItemCommand Update(MenuItem page, string? blazorPath, string? title = null) =>
        new(page.Id, page.ParentId, page.Key, title ?? page.DisplayName, page.Route, page.Component, string.Empty, page.DisplayOrder,
            page.Type, page.ModuleName, page.PermissionKey, page.IsActive, page.IsVisible, blazorPath);

    private static UpdateMenuItemCommandHandler UpdateHandler(TestDbContext db, IMemoryCache cache) =>
        new(db, new ModuleStatusReader(db), NullLogger<UpdateMenuItemCommandHandler>.Instance, cache);

    [Theory]
    [InlineData(null, BlazorRoute)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData(" /new ", "/new")]
    public async Task 更新規則_未提供保留_空白清除_有值更新_且Route不變(string? input, string? expected)
    {
        await using var db = NewDb();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var (_, page) = await SeedAsync(db, BlazorRoute);

        var result = await UpdateHandler(db, cache).Handle(Update(page, input), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var saved = await db.MenuItems.AsNoTracking().SingleAsync(m => m.Id == page.Id);
        saved.BlazorRoute.Should().Be(expected);
        saved.Route.Should().Be(VueRoute);
        saved.IsFieldCustomized(nameof(MenuItem.BlazorRoute)).Should().Be(expected != BlazorRoute);
    }

    [Theory]
    [InlineData("usermanagement")]
    [InlineData("https://example.com")]
    [InlineData("//example.com")]
    [InlineData("/\\example.com")]
    public async Task 格式錯誤_新增與更新皆拒絕_且不變更資料(string input)
    {
        await using var db = NewDb();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var (section, page) = await SeedAsync(db, BlazorRoute);

        var updated = await UpdateHandler(db, cache).Handle(Update(page, input, "新名稱"), CancellationToken.None);
        var created = await new CreateMenuItemCommandHandler(db, NullLogger<CreateMenuItemCommandHandler>.Instance, cache)
            .Handle(new CreateMenuItemCommand(section.Id, "NEW", "新", "/new", null, string.Empty, 1, MenuType.Page, "System", null, BlazorPath: input), CancellationToken.None);

        updated.IsSuccess.Should().BeFalse();
        created.IsSuccess.Should().BeFalse();
        (await db.MenuItems.CountAsync()).Should().Be(2);
        (await db.MenuItems.AsNoTracking().SingleAsync(m => m.Id == page.Id)).DisplayName.Should().Be("使用者管理");
    }

    [Fact]
    public void 長度上限為200()
    {
        MenuRouteRules.ValidateBlazorPath("/" + new string('a', 199)).Should().BeNull();
        MenuRouteRules.ValidateBlazorPath("/" + new string('a', 200)).Should().NotBeNull();
    }

    [Fact]
    public async Task 整筆受保護的節點_設定Blazor路由後其餘欄位仍受保護()
    {
        await using var db = NewDb();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var (_, page) = await SeedAsync(db, null, p => p.IsCustomized = true);

        await UpdateHandler(db, cache).Handle(Update(page, BlazorRoute), CancellationToken.None);

        var saved = await db.MenuItems.AsNoTracking().SingleAsync(m => m.Id == page.Id);
        saved.BlazorRoute.Should().Be(BlazorRoute);
        new DefaultMenuSyncOverwriteStrategy().CanOverwriteField(saved, nameof(MenuItem.Route)).Should().BeFalse();
    }

    [Fact]
    public void Vue更新請求不含blazorPath_解析為未提供()
    {
        const string json = """{"key":"PAGE","title":"使用者管理","path":"/user-management","icon":"","order":1,"type":2,"moduleName":"System","isActive":true,"isVisible":true}""";

        var request = JsonSerializer.Deserialize<UpdateMenuItemRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(request);
        request.BlazorPath.Should().BeNull();
        request.Path.Should().Be(VueRoute);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(BlazorRoute, true)]
    [InlineData(null, false)]
    [InlineData(BlazorRoute, false)]
    public async Task 所有查詢回傳一致_且Blazor路由不影響可見性(string? blazorRoute, bool hasPermission)
    {
        await using var db = NewDb();
        // 未設權限鍵值的頁面：可見性由 Route 推導，不得因 BlazorRoute 而改變
        var (_, page) = await SeedAsync(db, blazorRoute, p => p.PermissionKey = null);
        db.Add(new ControllerMetadata
        {
            Id = Guid.NewGuid(), ModuleName = "System", ModuleTitle = "System", ControllerName = "UserManagementController",
            ActionName = "Search", DisplayName = "使用者", PermissionKey = Key, Path = VueRoute, IsActive = true
        });
        await db.SaveChangesAsync();

        string[] permissions = hasPermission ? [Key] : [];
        var user = Substitute.For<ICurrentUserService>();
        user.UserId.Returns("u1");
        user.GetUserPermissionsAsync(Arg.Any<CancellationToken>()).Returns(new HashSet<string>());
        var scope = Substitute.For<IUserRuntimeScopeService>();
        scope.GetUserPermissionsAsync("u1", Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns(permissions);
        var registry = Substitute.For<IPermissionRegistry>();
        registry.GetAllPermissions().Returns([]);

        var sidebar = (await new GetUserMenuTreeQueryHandler(db, user, scope, Substitute.For<IHttpContextAccessor>(), registry,
            new ModuleStatusReader(db), NullLogger<GetUserMenuTreeQueryHandler>.Instance).Handle(new GetUserMenuTreeQuery(), CancellationToken.None)).Value;
        var login = await new DatabaseMenuResolutionStrategy(db, NullLogger<DatabaseMenuResolutionStrategy>.Instance).BuildMenuTreeAsync(permissions, false);
        var full = (await new GetFullMenuTreeQueryHandler(db, new ModuleStatusReader(db), NullLogger<GetFullMenuTreeQueryHandler>.Instance)
            .Handle(new GetFullMenuTreeQuery(), CancellationToken.None)).Value;
        var detail = (await new GetMenuItemByIdQueryHandler(db, NullLogger<GetMenuItemByIdQueryHandler>.Instance)
            .Handle(new GetMenuItemByIdQuery(page.Id), CancellationToken.None)).Value;

        sidebar.Should().HaveCount(hasPermission ? 1 : 0);
        login.Should().HaveCount(hasPermission ? 1 : 0);
        var pages = sidebar.SelectMany(s => s.Children).Concat(login.SelectMany(s => s.Menus)).Concat(full.SelectMany(s => s.Children)).ToList();
        pages.Should().HaveCount(hasPermission ? 3 : 1);
        pages.Should().OnlyContain(p => p.Path == VueRoute && p.BlazorPath == blazorRoute);
        detail.Path.Should().Be(VueRoute);
        detail.BlazorPath.Should().Be(blazorRoute);
    }
}
