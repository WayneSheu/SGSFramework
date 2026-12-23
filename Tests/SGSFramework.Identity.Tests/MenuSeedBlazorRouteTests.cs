using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using SGSFramework.AuthTokenBucket.Commands.MenuItems;
using SGSFramework.AuthTokenBucket.Configurations;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Permissions.Entities;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>選單同步：程式宣告的路徑寫入 BlazorRoute，不得蓋掉 Vue 使用的 Route</summary>
public sealed class MenuSeedBlazorRouteTests
{
    private const string Key = "SYSTEM.USERMANAGEMENT.READ";
    private const string Declared = "/sgsframework.system/usermanagement";
    private const string Vue = "/user-management";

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
            modelBuilder.ApplyConfiguration(new FunctionGroupOverrideConfiguration());
            modelBuilder.ApplyConfiguration(new PermissionConfiguration());
        }
    }

    private static TestDbContext NewDb() => new(new DbContextOptionsBuilder<TestDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    /// <summary>先同步建立節點，再調整成測試情境後重新同步，回傳最後的頁面節點</summary>
    private static async Task<MenuItem> SyncAsync(Action<MenuItem>? arrange, string? path = Declared)
    {
        await using var db = NewDb();
        db.Add(new ControllerMetadata
        {
            Id = Guid.NewGuid(), ModuleName = "SGSFramework.System", ModuleTitle = "系統管理", ControllerName = "UserManagementController",
            ActionName = "Search", DisplayName = "使用者列表", PermissionKey = Key, Path = path, IsActive = true, IsMenu = true
        });
        await db.SaveChangesAsync();
        var service = new MenuSeedService<TestDbContext>(db, NullLogger<MenuSeedService<TestDbContext>>.Instance);
        await service.SeedAndSyncMenusAsync();

        if (arrange is not null)
        {
            arrange(await db.MenuItems.SingleAsync(m => m.Type == MenuType.Page));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await service.SeedAndSyncMenusAsync();
        }

        return await db.MenuItems.AsNoTracking().SingleAsync(m => m.Type == MenuType.Page);
    }

    [Theory]
    [InlineData(Declared)]
    [InlineData(null)]
    public async Task 新節點_兩個路由皆填入(string? path)
    {
        var page = await SyncAsync(null, path);

        page.Route.Should().Be(Declared);
        page.BlazorRoute.Should().Be(Declared);
    }

    [Fact]
    public async Task 既有節點為Vue路由_只補Blazor路由_名稱不變()
    {
        var page = await SyncAsync(p => { p.Route = Vue; p.BlazorRoute = null; p.DisplayName = "使用者管理"; });

        page.Route.Should().Be(Vue);
        page.BlazorRoute.Should().Be(Declared);
        page.DisplayName.Should().Be("使用者管理");
    }

    [Fact]
    public async Task 程式宣告路徑變更_Route原本相同時一併更新_Vue路由則保留()
    {
        var shared = await SyncAsync(p => { p.Route = "/old"; p.BlazorRoute = "/old"; p.DisplayName = "舊名稱"; });
        var vue = await SyncAsync(p => { p.Route = Vue; p.BlazorRoute = "/old"; });

        shared.Route.Should().Be(Declared);
        shared.BlazorRoute.Should().Be(Declared);
        shared.DisplayName.Should().Be("使用者列表");
        vue.Route.Should().Be(Vue);
        vue.BlazorRoute.Should().Be(Declared);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/custom")]
    public async Task 管理者自訂或清除Blazor路由_同步不覆寫(string? customized)
    {
        var page = await SyncAsync(p =>
        {
            p.Route = Vue;
            p.BlazorRoute = customized;
            p.MarkFieldsAsCustomized([nameof(MenuItem.BlazorRoute)]);
        });

        page.Route.Should().Be(Vue);
        page.BlazorRoute.Should().Be(customized);
    }

    // ===== 自訂內容不可被同步覆寫 =====

    private const string Module = "SGSFramework.System";
    private const string Controller = "UserManagementController";
    private static readonly string[] AllFields =
    [
        nameof(MenuItem.ParentId), nameof(MenuItem.DisplayName), nameof(MenuItem.Icon), nameof(MenuItem.Route), nameof(MenuItem.BlazorRoute),
        nameof(MenuItem.Component), nameof(MenuItem.DisplayOrder), nameof(MenuItem.IsActive), nameof(MenuItem.IsVisible)
    ];

    private static object? Read(MenuItem item, string field) => typeof(MenuItem).GetProperty(field)?.GetValue(item);

    /// <summary>
    /// 建立選單 → 管理者調整全部節點的所有欄位並標記自訂 → 程式宣告全面變更 → 執行所有同步入口，比對自訂欄位是否不變
    /// </summary>
    private static async Task AssertProtectedAsync(Action<MenuItem> markCustomized, IReadOnlyCollection<string> protectedFields)
    {
        await using var db = NewDb();
        var meta = new ControllerMetadata
        {
            Id = Guid.NewGuid(), ModuleName = Module, ModuleTitle = "系統管理", ControllerName = Controller, ControllerTitle = "使用者管理",
            ActionName = "Search", DisplayName = "使用者列表", PermissionKey = Key, Path = "/old", IsActive = true, IsMenu = true
        };
        db.Add(meta);
        await db.SaveChangesAsync();
        var service = WithGroups(db);
        await service.SeedAndSyncMenusAsync();

        var other = new MenuItem { Id = Guid.NewGuid(), Key = "OTHER", DisplayName = "其他", Type = MenuType.Section, ModuleName = "Other", IsCustomized = true };
        db.Add(other);
        foreach (var item in await db.MenuItems.Where(m => m.Key != "OTHER").ToListAsync())
        {
            if (item.Type is MenuType.Page or MenuType.Group) item.ParentId = other.Id;
            if (item.Type == MenuType.Section) item.ParentId = null;
            item.DisplayName = "自訂" + item.Type;
            item.Icon = "custom-icon";
            item.Route = "/custom-vue";
            item.BlazorRoute = "/custom-blazor";
            item.Component = "Custom";
            item.DisplayOrder = 777;
            item.IsActive = false;
            item.IsVisible = false;
            markCustomized(item);
        }
        meta.Path = "/new"; meta.DisplayName = "新名稱"; meta.Icon = "new"; meta.DisplayOrder = 5; meta.IsCustomized = true;
        await db.SaveChangesAsync();
        var before = await db.MenuItems.AsNoTracking().ToListAsync();
        db.ChangeTracker.Clear();

        await service.SeedAndSyncMenusAsync();
        await service.SyncFunctionMenuAsync(meta.Id);
        await service.SyncControllerMenuAsync(Module, Controller, true, "新群組", "new", 9);

        var after = await db.MenuItems.AsNoTracking().ToListAsync();
        after.Should().HaveCount(before.Count);
        foreach (var expected in before)
        {
            var actual = after.Single(m => m.Id == expected.Id);
            foreach (var field in protectedFields)
            {
                Read(actual, field).Should().Be(Read(expected, field), "{0} 的 {1} 已自訂", expected.Type, field);
            }
        }
    }

    [Fact]
    public Task 所有欄位皆自訂_所有同步入口都不覆寫() =>
        AssertProtectedAsync(item => item.MarkFieldsAsCustomized(AllFields), AllFields);

    [Theory]
    [InlineData(nameof(MenuItem.ParentId))]
    [InlineData(nameof(MenuItem.DisplayName))]
    [InlineData(nameof(MenuItem.Icon))]
    [InlineData(nameof(MenuItem.Route))]
    [InlineData(nameof(MenuItem.BlazorRoute))]
    [InlineData(nameof(MenuItem.Component))]
    [InlineData(nameof(MenuItem.DisplayOrder))]
    [InlineData(nameof(MenuItem.IsActive))]
    [InlineData(nameof(MenuItem.IsVisible))]
    public Task 只自訂單一欄位_該欄位不覆寫(string field) =>
        AssertProtectedAsync(item => item.MarkFieldsAsCustomized([field]), [field]);

    [Fact]
    public Task 整筆受保護的節點_再編輯單一欄位後_其餘欄位仍不覆寫() =>
        AssertProtectedAsync(item =>
        {
            item.IsCustomized = true;
            item.MarkFieldsAsCustomized([nameof(MenuItem.DisplayName)]);
        }, AllFields);

    [Fact]
    public async Task 手動新增的節點_Key與程式功能相同_同步不覆寫()
    {
        await using var db = NewDb();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var section = new MenuItem { Id = Guid.NewGuid(), Key = "MANUAL", DisplayName = "手動區塊", Type = MenuType.Section, ModuleName = "Other" };
        db.Add(section);
        await db.SaveChangesAsync();
        var created = await new CreateMenuItemCommandHandler(db, NullLogger<CreateMenuItemCommandHandler>.Instance, cache)
            .Handle(new CreateMenuItemCommand(section.Id, Key, "我的頁面", Vue, null, "mine", 42, MenuType.Page, "Other", Key), CancellationToken.None);
        db.Add(new ControllerMetadata
        {
            Id = Guid.NewGuid(), ModuleName = Module, ModuleTitle = "系統管理", ControllerName = Controller, ActionName = "Search",
            DisplayName = "使用者列表", Icon = "seed", PermissionKey = Key, Path = Declared, IsActive = true, IsMenu = true
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await new MenuSeedService<TestDbContext>(db, NullLogger<MenuSeedService<TestDbContext>>.Instance).SeedAndSyncMenusAsync();

        created.IsSuccess.Should().BeTrue();
        var page = await db.MenuItems.AsNoTracking().SingleAsync(m => m.Id == created.Value);
        page.Should().BeEquivalentTo(new { ParentId = (Guid?)section.Id, DisplayName = "我的頁面", Icon = "mine", Route = Vue, BlazorRoute = (string?)null, DisplayOrder = 42 });
    }

    // ===== 重建選單後還原自訂內容 =====

    private static async Task<(TestDbContext Db, MenuSeedService<TestDbContext> Service)> SeededAsync()
    {
        var db = NewDb();
        db.AddRange(
            new ControllerMetadata
            {
                Id = Guid.NewGuid(), ModuleName = Module, ModuleTitle = "系統管理", ControllerName = Controller, ControllerTitle = "使用者管理",
                ActionName = "Search", DisplayName = "使用者列表", PermissionKey = Key, Path = Declared, IsActive = true, IsMenu = true
            },
            new ControllerMetadata
            {
                Id = Guid.NewGuid(), ModuleName = Module, ModuleTitle = "系統管理", ControllerName = "RoleController", ControllerTitle = "角色管理",
                ActionName = "Search", DisplayName = "角色列表", PermissionKey = "ROLE.READ", Path = "/roles", IsActive = true, IsMenu = true
            });
        await db.SaveChangesAsync();
        var service = WithGroups(db);
        await service.SeedAndSyncMenusAsync();
        return (db, service);
    }

    /// <summary>維持群組層級的同步服務（驗證群組節點的保護與還原）</summary>
    private static MenuSeedService<TestDbContext> WithGroups(TestDbContext db) =>
        new(db, NullLogger<MenuSeedService<TestDbContext>>.Instance, options: Microsoft.Extensions.Options.Options.Create(new SeedMenuOptions { FlattenSinglePageGroups = false }));

    private static async Task RebuildAsync(TestDbContext db, MenuSeedService<TestDbContext> service)
    {
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var backup = await service.RebuildMenusAsync();
        if (backup is not null) File.Delete(backup);
        db.ChangeTracker.Clear();
    }

    private static Task<MenuItem> ByKeyAsync(TestDbContext db, string key) => db.MenuItems.AsNoTracking().SingleAsync(m => m.Key == key);

    [Fact]
    public async Task 重建_還原自訂欄位_未自訂欄位恢復預設()
    {
        var (db, service) = await SeededAsync();
        await using var _ = db;
        var page = await db.MenuItems.SingleAsync(m => m.Key == Key);
        page.DisplayName = "自訂名稱";
        page.DisplayOrder = 777;
        page.Icon = "未標記的圖示";
        page.MarkFieldsAsCustomized([nameof(MenuItem.DisplayName), nameof(MenuItem.DisplayOrder)]);

        await RebuildAsync(db, service);

        var after = await ByKeyAsync(db, Key);
        after.DisplayName.Should().Be("自訂名稱");
        after.DisplayOrder.Should().Be(777);
        after.Icon.Should().Be("fa-solid fa-file");
        after.CustomizedFields.Should().Be("DisplayName,DisplayOrder");
        after.IsCustomized.Should().BeTrue();
    }

    [Fact]
    public async Task 重建_手動節點與未標記的上層補回_移入的頁面仍在原位_空群組隱藏()
    {
        var (db, service) = await SeededAsync();
        await using var _ = db;
        var label = new MenuItem { Id = Guid.NewGuid(), Key = "MY_LABEL", DisplayName = "未標記標題", Type = MenuType.Label };
        var section = new MenuItem { Id = Guid.NewGuid(), ParentId = label.Id, Key = "MY_SECTION", DisplayName = "手動區塊", Type = MenuType.Section, IsCustomized = true };
        var link = new MenuItem { Id = Guid.NewGuid(), ParentId = section.Id, Key = "MY_LINK", DisplayName = "手動頁面", Route = "/x", Type = MenuType.Page, IsCustomized = true };
        db.AddRange(label, section, link);
        var group = await db.MenuItems.SingleAsync(m => m.Key.StartsWith("GRP_") && m.DisplayName == "使用者管理");
        group.IsVisible = false;
        var page = await db.MenuItems.SingleAsync(m => m.Key == Key);
        page.ParentId = section.Id;
        page.MarkFieldsAsCustomized([nameof(MenuItem.ParentId)]);

        await RebuildAsync(db, service);
        await service.SeedAndSyncMenusAsync();

        var newLabel = await ByKeyAsync(db, "MY_LABEL");
        var newSection = await ByKeyAsync(db, "MY_SECTION");
        newSection.ParentId.Should().Be(newLabel.Id);
        (await ByKeyAsync(db, "MY_LINK")).Should().BeEquivalentTo(new { ParentId = (Guid?)newSection.Id, DisplayName = "手動頁面", Route = "/x", IsCustomized = true });
        (await ByKeyAsync(db, Key)).ParentId.Should().Be(newSection.Id);
        (await ByKeyAsync(db, group.Key)).IsVisible.Should().BeFalse();
    }

    [Fact]
    public async Task 重建_保留未標記的Vue路由_過期節點不補回()
    {
        var (db, service) = await SeededAsync();
        await using var _ = db;
        (await db.MenuItems.SingleAsync(m => m.Key == Key)).Route = Vue;
        db.Add(new MenuItem { Id = Guid.NewGuid(), Key = "OLD", DisplayName = "過期", Route = "/old", BlazorRoute = "/old", Type = MenuType.Page });

        await RebuildAsync(db, service);

        var after = await ByKeyAsync(db, Key);
        after.Route.Should().Be(Vue);
        after.BlazorRoute.Should().Be(Declared);
        (await db.MenuItems.AnyAsync(m => m.Key == "OLD")).Should().BeFalse();
    }

    [Fact]
    public async Task 重建_與程式功能同Key的手動節點_整筆保留()
    {
        var (db, service) = await SeededAsync();
        await using var _ = db;
        var page = await db.MenuItems.SingleAsync(m => m.Key == Key);
        page.ParentId = null; page.DisplayName = "我的"; page.Route = Vue; page.BlazorRoute = null; page.PermissionKey = "MINE"; page.ControllerId = null;
        page.IsCustomized = true;
        var expected = new { page.ParentId, page.DisplayName, page.Route, page.BlazorRoute, page.PermissionKey, page.ControllerId, page.IsCustomized, page.CustomizedFields };

        await RebuildAsync(db, service);
        await RebuildAsync(db, service);

        (await ByKeyAsync(db, Key)).Should().BeEquivalentTo(expected);
    }
}
