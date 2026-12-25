using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Configurations;
using SGSFramework.AuthTokenBucket.HostedServices;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Permissions.Entities;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>選單種子：省略單頁群組與啟動開關</summary>
public sealed class MenuSeedFlattenTests
{
    private const string Module = "SYS";
    private const string SectionKey = "SEC_SYS";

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

    private static MenuSeedService<TestDbContext> Service(TestDbContext db, bool flatten = true) =>
        new(db, NullLogger<MenuSeedService<TestDbContext>>.Instance, options: Microsoft.Extensions.Options.Options.Create(new SeedMenuOptions { FlattenSinglePageGroups = flatten }));

    private static ControllerMetadata Function(string controller, string title, string key, string name, int order = 1, int controllerOrder = 10, bool isMenu = true) => new()
    {
        Id = Guid.NewGuid(), ModuleName = Module, ModuleTitle = "系統管理", ControllerName = controller, ControllerTitle = title, ControllerOrder = controllerOrder,
        ActionName = key, DisplayName = name, DisplayOrder = order, PermissionKey = key, Path = "/" + key, IsActive = true, IsMenu = isMenu
    };

    private static async Task SeedAsync(TestDbContext db, bool flatten = true)
    {
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await Service(db, flatten).SeedAndSyncMenusAsync();
        db.ChangeTracker.Clear();
    }

    private static Task<MenuItem> NodeAsync(TestDbContext db, string key) => db.MenuItems.SingleAsync(m => m.Key == key);

    private static async Task<string?> ParentKeyAsync(TestDbContext db, string key)
    {
        var node = await NodeAsync(db, key);
        return await db.MenuItems.Where(m => m.Id == node.ParentId).Select(m => m.Key).SingleOrDefaultAsync();
    }

    [Fact]
    public async Task 全新資料庫_單頁直屬模組並沿用Controller排序_多頁保留群組()
    {
        await using var db = NewDb();
        db.AddRange(
            Function("USER", "使用者管理", "USER.READ", "使用者管理", order: 9, controllerOrder: 10),
            Function("ROLE", "角色管理", "ROLE.READ", "角色清單", order: 1, controllerOrder: 20),
            Function("ROLE", "角色管理", "ROLE.AUDIT", "權限變更審核", order: 2, controllerOrder: 20));

        await SeedAsync(db);

        (await ParentKeyAsync(db, "USER.READ")).Should().Be(SectionKey);
        (await NodeAsync(db, "USER.READ")).DisplayOrder.Should().Be(10);
        (await ParentKeyAsync(db, "ROLE.READ")).Should().Be("GRP_SYS_ROLE");
        (await ParentKeyAsync(db, "ROLE.AUDIT")).Should().Be("GRP_SYS_ROLE");
        (await db.MenuItems.AnyAsync(m => m.Key == "GRP_SYS_USER")).Should().BeFalse();
    }

    [Fact]
    public async Task 群組與模組同名_多頁也直屬模組_依序排列()
    {
        await using var db = NewDb();
        db.AddRange(
            Function("FILE", "系統管理", "FILE.B", "乙", order: 2, controllerOrder: 27),
            Function("FILE", "系統管理", "FILE.A", "甲", order: 1, controllerOrder: 27));

        await SeedAsync(db);

        (await ParentKeyAsync(db, "FILE.A")).Should().Be(SectionKey);
        (await ParentKeyAsync(db, "FILE.B")).Should().Be(SectionKey);
        (await NodeAsync(db, "FILE.A")).DisplayOrder.Should().Be(27);
        (await NodeAsync(db, "FILE.B")).DisplayOrder.Should().Be(28);
    }

    [Fact]
    public async Task 共用權限鍵的兩個功能_只算一頁()
    {
        await using var db = NewDb();
        var paged = Function("USER", "使用者管理", "USER.READ", "分頁查詢");
        paged.ActionName = "Paged";
        db.AddRange(Function("USER", "使用者管理", "USER.READ", "使用者管理"), paged);

        await SeedAsync(db);

        (await ParentKeyAsync(db, "USER.READ")).Should().Be(SectionKey);
    }

    [Fact]
    public async Task 既有四層選單_同步後省略群組_名稱與識別碼不變_重複執行結果相同()
    {
        await using var db = NewDb();
        db.Add(Function("USER", "使用者管理", "USER.READ", "新名稱", order: 9));
        await SeedAsync(db, flatten: false);
        var before = await NodeAsync(db, "USER.READ");
        before.DisplayName = "舊名稱";
        (await ParentKeyAsync(db, "USER.READ")).Should().Be("GRP_SYS_USER");

        await SeedAsync(db);
        await SeedAsync(db);

        var after = await NodeAsync(db, "USER.READ");
        after.Should().BeEquivalentTo(new { before.Id, DisplayName = "舊名稱", DisplayOrder = 10 });
        (await ParentKeyAsync(db, "USER.READ")).Should().Be(SectionKey);
        (await NodeAsync(db, "GRP_SYS_USER")).IsVisible.Should().BeFalse();
    }

    [Theory]
    [InlineData("群組已自訂")]
    [InlineData("群組已隱藏")]
    [InlineData("頁面上層已自訂")]
    [InlineData("含其他頁面")]
    public async Task 管理者調整過的群組_維持現狀(string scenario)
    {
        await using var db = NewDb();
        db.Add(Function("USER", "使用者管理", "USER.READ", "使用者管理"));
        await SeedAsync(db, flatten: false);
        var group = await NodeAsync(db, "GRP_SYS_USER");
        switch (scenario)
        {
            case "群組已自訂": group.MarkFieldsAsCustomized([nameof(MenuItem.DisplayName)]); break;
            case "群組已隱藏": group.IsVisible = false; break;
            case "頁面上層已自訂": (await NodeAsync(db, "USER.READ")).MarkFieldsAsCustomized([nameof(MenuItem.ParentId)]); break;
            case "含其他頁面": db.Add(new MenuItem { Id = Guid.NewGuid(), Key = "X", DisplayName = "X", ParentId = group.Id, Type = MenuType.Page }); break;
        }
        bool visible = group.IsVisible;

        await SeedAsync(db);

        (await ParentKeyAsync(db, "USER.READ")).Should().Be("GRP_SYS_USER");
        (await NodeAsync(db, "GRP_SYS_USER")).IsVisible.Should().Be(visible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 新增第二頁_恢復群組_移除後再次省略(bool groupExisted)
    {
        await using var db = NewDb();
        db.Add(Function("USER", "使用者管理", "USER.READ", "使用者管理", order: 9));
        await SeedAsync(db, flatten: !groupExisted);
        await SeedAsync(db);
        var second = Function("USER", "使用者管理", "USER.AUDIT", "稽核", order: 3);
        db.Add(second);

        await SeedAsync(db);

        (await ParentKeyAsync(db, "USER.READ")).Should().Be("GRP_SYS_USER");
        (await NodeAsync(db, "USER.READ")).DisplayOrder.Should().Be(9);
        (await ParentKeyAsync(db, "USER.AUDIT")).Should().Be("GRP_SYS_USER");
        (await NodeAsync(db, "GRP_SYS_USER")).IsVisible.Should().BeTrue();

        (await db.Set<ControllerMetadata>().SingleAsync(m => m.Id == second.Id)).IsMenu = false;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await Service(db).SyncFunctionMenuAsync(second.Id);
        db.ChangeTracker.Clear();

        (await NodeAsync(db, "USER.AUDIT")).IsVisible.Should().BeFalse();
        (await ParentKeyAsync(db, "USER.READ")).Should().Be(SectionKey);
        (await NodeAsync(db, "GRP_SYS_USER")).IsVisible.Should().BeFalse();
    }

    [Fact]
    public async Task 管理者已將頁面移出群組_不會被拉回()
    {
        await using var db = NewDb();
        db.AddRange(
            Function("ROLE", "角色管理", "ROLE.READ", "角色清單"),
            Function("ROLE", "角色管理", "ROLE.AUDIT", "審核", order: 2));
        await SeedAsync(db);
        var section = await NodeAsync(db, SectionKey);
        (await NodeAsync(db, "ROLE.READ")).ParentId = section.Id;

        await SeedAsync(db);
        await SeedAsync(db, flatten: false);

        (await ParentKeyAsync(db, "ROLE.READ")).Should().Be(SectionKey);
        (await ParentKeyAsync(db, "ROLE.AUDIT")).Should().Be("GRP_SYS_ROLE");
    }

    [Fact]
    public async Task 指定為選單群組的Controller_頁面移回群組_取消後再次省略()
    {
        await using var db = NewDb();
        db.Add(Function("USER", "使用者管理", "USER.READ", "使用者管理"));
        await SeedAsync(db);
        var setting = new FunctionGroupOverride { Id = Guid.NewGuid(), Level = FunctionGroupLevel.Controller, ModuleName = Module, ControllerName = "USER", IsMenu = true };
        db.Add(setting);
        await db.SaveChangesAsync();

        await Service(db).SyncControllerMenuAsync(Module, "USER", true, "帳號", "i", 5);
        await SeedAsync(db);

        (await ParentKeyAsync(db, "USER.READ")).Should().Be("GRP_SYS_USER");
        (await db.MenuItems.CountAsync(m => m.Type == MenuType.Group && m.IsVisible)).Should().Be(1);

        db.Remove(await db.Set<FunctionGroupOverride>().SingleAsync());
        await db.SaveChangesAsync();
        await Service(db).SyncControllerMenuAsync(Module, "USER", false, null, null, 0);

        (await ParentKeyAsync(db, "USER.READ")).Should().Be(SectionKey);
    }

    [Fact]
    public async Task 入口改由同權限鍵的另一功能代表_頁面改綁定_位置不變()
    {
        await using var db = NewDb();
        var old = Function("USER", "使用者管理", "USER.READ", "分頁查詢");
        db.Add(old);
        await SeedAsync(db);
        var custom = new MenuItem { Id = Guid.NewGuid(), Key = "SEC_X", DisplayName = "其他", Type = MenuType.Section };
        db.Add(custom);
        (await NodeAsync(db, "USER.READ")).ParentId = custom.Id;
        (await db.Set<ControllerMetadata>().SingleAsync()).IsMenu = false;
        var entry = Function("USER", "使用者管理", "USER.READ", "使用者管理");
        entry.ActionName = "Get";
        db.Add(entry);

        await SeedAsync(db);

        (await NodeAsync(db, "USER.READ")).Should().BeEquivalentTo(new { ControllerId = (Guid?)entry.Id, ParentId = (Guid?)custom.Id, IsVisible = true });
    }

    [Fact]
    public async Task 重建_省略一般群組_保留已自訂的群組()
    {
        await using var db = NewDb();
        db.AddRange(Function("USER", "使用者管理", "USER.READ", "使用者管理"), Function("CFG", "系統配置", "CFG.READ", "系統配置"));
        await SeedAsync(db, flatten: false);
        var group = await NodeAsync(db, "GRP_SYS_CFG");
        group.DisplayName = "我的群組";
        group.MarkFieldsAsCustomized([nameof(MenuItem.DisplayName)]);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var backup = await Service(db).RebuildMenusAsync();
        if (backup is not null) File.Delete(backup);
        await SeedAsync(db);

        (await ParentKeyAsync(db, "USER.READ")).Should().Be(SectionKey);
        (await db.MenuItems.AnyAsync(m => m.Key == "GRP_SYS_USER")).Should().BeFalse();
        (await ParentKeyAsync(db, "CFG.READ")).Should().Be("GRP_SYS_CFG");
        (await NodeAsync(db, "GRP_SYS_CFG")).DisplayName.Should().Be("我的群組");
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task 啟動開關_關閉時不執行同步(bool enabled, int expected)
    {
        var seeder = Substitute.For<IMenuSeedService>();
        await using var provider = new ServiceCollection().AddSingleton(seeder).BuildServiceProvider();
        var hosted = new MenuSeedHostedService(provider, NullLogger<MenuSeedHostedService>.Instance, Microsoft.Extensions.Options.Options.Create(new SeedMenuOptions { Enabled = enabled }));

        await hosted.StartedAsync(CancellationToken.None);

        await seeder.Received(expected).SeedAndSyncMenusAsync(Arg.Any<CancellationToken>());
    }
}
