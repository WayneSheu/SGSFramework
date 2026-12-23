using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using SGSFramework.AuthTokenBucket.Commands.MenuItems;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Permissions.Entities;
using SGSFramework.Core.Results;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>管理者刪除的選單節點，不因同步或重建而還原</summary>
public sealed class MenuSeedDeleteTests
{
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

    private static MenuSeedService<TestDbContext> Service(TestDbContext db) => new(db, NullLogger<MenuSeedService<TestDbContext>>.Instance);

    private static ControllerMetadata Function(string controller, string key, string? permissionKey = null, string action = "Get") => new()
    {
        Id = Guid.NewGuid(), ModuleName = "SYS", ModuleTitle = "系統管理", ControllerName = controller, ControllerTitle = controller + " 群組",
        ActionName = action, DisplayName = key, PermissionKey = permissionKey ?? key, Path = "/" + key, IsActive = true, IsMenu = true
    };

    private static async Task SyncAsync(TestDbContext db)
    {
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await Service(db).SeedAndSyncMenusAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<Result<bool>> DeleteAsync(TestDbContext db, string key)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var id = (await db.MenuItems.AsNoTracking().SingleAsync(m => m.Key == key)).Id;
        var result = await new DeleteMenuItemCommandHandler(db, NullLogger<DeleteMenuItemCommandHandler>.Instance, cache)
            .Handle(new DeleteMenuItemCommand(id), CancellationToken.None);
        db.ChangeTracker.Clear();
        return result;
    }

    private static Task<bool> ExistsAsync(TestDbContext db, string key) => db.MenuItems.AnyAsync(m => m.Key == key);

    [Fact]
    public async Task 刪除頁面後_同步與重建皆不還原_其他頁面不受影響()
    {
        await using var db = NewDb();
        db.AddRange(Function("USER", "USER.READ"), Function("CFG", "CFG.READ"));
        await SyncAsync(db);

        (await DeleteAsync(db, "USER.READ")).IsSuccess.Should().BeTrue();
        await SyncAsync(db);
        (await ExistsAsync(db, "USER.READ")).Should().BeFalse();

        if (await Service(db).RebuildMenusAsync() is { } backup) File.Delete(backup);
        (await ExistsAsync(db, "USER.READ")).Should().BeFalse();
        (await ExistsAsync(db, "CFG.READ")).Should().BeTrue();
        (await db.Set<ControllerMetadata>().SingleAsync(m => m.ControllerName == "USER"))
            .Should().BeEquivalentTo(new { IsMenu = false, IsCustomized = true });
    }

    [Fact]
    public async Task 刪除後_於系統功能管理重新開啟_頁面恢復()
    {
        await using var db = NewDb();
        var function = Function("USER", "USER.READ");
        db.AddRange(function, Function("CFG", "CFG.READ"));
        await SyncAsync(db);
        await DeleteAsync(db, "USER.READ");

        (await db.Set<ControllerMetadata>().SingleAsync(m => m.Id == function.Id)).IsMenu = true;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await Service(db).SyncFunctionMenuAsync(function.Id);

        (await ExistsAsync(db, "USER.READ")).Should().BeTrue();
    }

    [Fact]
    public async Task 多個功能共用同一頁_刪除後不由另一功能補回()
    {
        await using var db = NewDb();
        db.AddRange(Function("USER", "USER.READ"), Function("USER", "USER.PAGED", "USER.READ", "GetPaged"), Function("CFG", "CFG.READ"));
        await SyncAsync(db);

        await DeleteAsync(db, "USER.READ");
        await SyncAsync(db);

        (await db.MenuItems.AnyAsync(m => m.PermissionKey == "USER.READ")).Should().BeFalse();
    }

    [Fact]
    public async Task 無權限鍵的頁面_刪除後不還原()
    {
        await using var db = NewDb();
        db.AddRange(Function("TASK", "", "", "Search"), Function("CFG", "CFG.READ"));
        await SyncAsync(db);

        await DeleteAsync(db, "PAG_TASK_SEARCH");
        await SyncAsync(db);

        (await ExistsAsync(db, "PAG_TASK_SEARCH")).Should().BeFalse();
    }

    [Fact]
    public async Task 系統功能管理入口_不可刪除()
    {
        await using var db = NewDb();
        db.Add(Function(FunctionStatusRules.ProtectedControllerName, "FUNC.READ"));
        await SyncAsync(db);

        (await DeleteAsync(db, "FUNC.READ")).IsSuccess.Should().BeFalse();

        (await ExistsAsync(db, "FUNC.READ")).Should().BeTrue();
        (await db.Set<ControllerMetadata>().SingleAsync()).IsMenu.Should().BeTrue();
    }

    [Fact]
    public async Task 頁面全數移走後刪除空群組與空區塊_同步不補回()
    {
        await using var db = NewDb();
        db.AddRange(Function("ROLE", "ROLE.READ"), Function("ROLE", "ROLE.AUDIT", action: "Audit"));
        await SyncAsync(db);
        var custom = new MenuItem { Id = Guid.NewGuid(), Key = "SEC_X", DisplayName = "其他", Type = MenuType.Section };
        db.Add(custom);
        foreach (var page in await db.MenuItems.Where(m => m.Type == MenuType.Page).ToListAsync())
        {
            page.ParentId = custom.Id;
            page.MarkFieldsAsCustomized([nameof(MenuItem.ParentId)]);
        }
        await db.SaveChangesAsync();

        (await DeleteAsync(db, "GRP_SYS_ROLE")).IsSuccess.Should().BeTrue();
        (await DeleteAsync(db, "SEC_SYS")).IsSuccess.Should().BeTrue();
        await SyncAsync(db);

        (await ExistsAsync(db, "GRP_SYS_ROLE")).Should().BeFalse();
        (await ExistsAsync(db, "SEC_SYS")).Should().BeFalse();
        (await db.MenuItems.CountAsync(m => m.ParentId == custom.Id)).Should().Be(2);
    }

    [Fact]
    public async Task 指定為選單群組的空群組_刪除後一併取消指定()
    {
        await using var db = NewDb();
        var function = Function("USER", "USER.LIST");
        function.IsMenu = false;
        db.AddRange(function, Function("CFG", "CFG.READ"),
            new FunctionGroupOverride { Level = FunctionGroupLevel.Controller, ModuleName = "SYS", ControllerName = "USER", IsMenu = true });
        await SyncAsync(db);

        await DeleteAsync(db, "GRP_SYS_USER");
        await SyncAsync(db);

        (await ExistsAsync(db, "GRP_SYS_USER")).Should().BeFalse();
        (await db.Set<FunctionGroupOverride>().SingleAsync()).IsMenu.Should().BeFalse();
    }
}
