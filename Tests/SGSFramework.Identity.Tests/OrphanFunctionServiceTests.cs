using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Modules;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Identity.Services;
using System.Reflection;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>
/// 孤兒功能偵測與手動清除行為測試
/// </summary>
public sealed class OrphanFunctionServiceTests
{
    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfiguration(new ControllerMetadataConfig());
            modelBuilder.ApplyConfiguration(new MenuItemConfiguration());
            modelBuilder.ApplyConfiguration(new FunctionStatusLogConfiguration());
            modelBuilder.Entity<ModuleMetadata>().HasKey(m => m.ModuleName);
        }
    }

    /// <summary>模擬目前仍存在於程式碼中的 Controller</summary>
    private sealed class LiveController
    {
        public void Keep() { }
        public Task KeepAsync() => Task.CompletedTask;
    }

    private const string LiveName = nameof(LiveController);

    private readonly TestDbContext _db = new(new DbContextOptionsBuilder<TestDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options);

    private readonly IPermissionChangeNotifier _notifier = Substitute.For<IPermissionChangeNotifier>();
    private readonly IModuleStatusReader _moduleStatus = Substitute.For<IModuleStatusReader>();
    private readonly ICurrentUserService _user = Substitute.For<ICurrentUserService>();
    private readonly IActionDescriptorCollectionProvider _actions = Substitute.For<IActionDescriptorCollectionProvider>();
    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());

    public OrphanFunctionServiceTests()
    {
        _moduleStatus.GetInactiveModuleNamesAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        _moduleStatus.GetInstalledModuleNamesAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>([FunctionStatusRules.ProtectedModuleName, "SGS.Modules.LOG"], StringComparer.OrdinalIgnoreCase));
        _user.UserName.Returns("admin");
        SetLiveActions(nameof(LiveController.Keep), nameof(LiveController.KeepAsync));
    }

    private void SetLiveActions(params string[] methodNames)
    {
        var items = methodNames.Select(n => (Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor)new ControllerActionDescriptor
        {
            ControllerTypeInfo = typeof(LiveController).GetTypeInfo(),
            MethodInfo = typeof(LiveController).GetMethod(n)!,
            ControllerName = "Live",
            ActionName = n
        }).ToList();
        _actions.ActionDescriptors.Returns(new ActionDescriptorCollection(items, 1));
    }

    private OrphanFunctionService CreateSut() =>
        new(_db, _actions, _cache, _user, _notifier, _moduleStatus, TimeProvider.System, NullLogger<OrphanFunctionService>.Instance);

    private ControllerMetadata AddRow(string module, string controller, string action, bool active = false, bool manual = false)
    {
        var row = new ControllerMetadata
        {
            Id = Guid.NewGuid(),
            ModuleName = module,
            ModuleTitle = module,
            ControllerName = controller,
            ActionName = action,
            DisplayName = action,
            PermissionKey = $"{module}.{controller}.{action}".ToUpperInvariant(),
            IsActive = active,
            IsManuallyDisabled = manual
        };
        _db.Set<ControllerMetadata>().Add(row);
        _db.SaveChanges();
        return row;
    }

    [Fact]
    public async Task 程式碼已移除且已軟停用的列_應列為孤兒()
    {
        var orphan = AddRow("Mod", "GoneController", "Run");

        var result = await CreateSut().GetOrphansAsync();

        result.Should().ContainSingle(o => o.Id == orphan.Id);
    }

    [Fact]
    public async Task 程式碼仍存在的列_即使未啟用也不是孤兒_含Async後綴比對()
    {
        AddRow("Mod", LiveName, "Keep");
        AddRow("Mod", LiveName, "KeepAsync");
        AddRow("Mod", LiveName, "INDEX");

        var result = await CreateSut().GetOrphansAsync();

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Controller仍在但動作已移除_該動作為孤兒()
    {
        var orphan = AddRow("Mod", LiveName, "RemovedAction");

        var result = await CreateSut().GetOrphansAsync();

        result.Should().ContainSingle(o => o.Id == orphan.Id);
    }

    [Fact]
    public async Task 啟用中_手動停用_核心模組_停用模組_皆不列為孤兒()
    {
        AddRow("Mod", "GoneController", "Active", active: true);
        AddRow("Mod", "GoneController", "Manual", manual: true);
        AddRow(FunctionStatusRules.ProtectedModuleName, "GoneController", "Core");
        AddRow("InactiveMod", "GoneController", "X");
        _moduleStatus.GetInactiveModuleNamesAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(["InactiveMod"], StringComparer.OrdinalIgnoreCase));

        var result = await CreateSut().GetOrphansAsync();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task 已卸載模組的殘留功能列_即使程式碼仍在_也列為孤兒供清除()
    {
        AddRow("RemovedMod", LiveName, "Keep", active: false);
        FunctionStatusRules.MarkModuleRemoved("RemovedMod");

        try
        {
            var result = await CreateSut().GetOrphansAsync();
            result.Should().ContainSingle(o => o.ModuleName == "RemovedMod");
        }
        finally
        {
            FunctionStatusRules.UnmarkModuleRemoved("RemovedMod");
        }
    }

    [Fact]
    public async Task 卸載後不需重新啟動_即可清除_停用中的模組仍保留()
    {
        const string removed = "SGS.Modules.RemovedNow";
        var orphan = AddRow(removed, LiveName, "Keep");
        var section = AddMenu("SEC_REMOVED", MenuType.Section, removed);
        AddMenu("REMOVED.KEEP", MenuType.Page, removed, section, orphan.Id);
        AddRow("SGS.Modules.Disabled", "GoneController", "X");
        _db.Set<ModuleMetadata>().Add(new ModuleMetadata { ModuleName = "SGS.Modules.Disabled", IsActive = false });
        _db.SaveChanges();

        // 使用實際的 ModuleStatusReader：已卸載的模組會同時出現在「停用」名單
        var tokenDb = Substitute.For<ITokenDbContext>();
        tokenDb.Set<ModuleMetadata>().Returns(_ => _db.Set<ModuleMetadata>());
        var sut = new OrphanFunctionService(_db, _actions, _cache, _user, _notifier, new ModuleStatusReader(tokenDb),
            TimeProvider.System, NullLogger<OrphanFunctionService>.Instance);
        FunctionStatusRules.MarkModuleRemoved(removed);

        try
        {
            (await sut.GetOrphansAsync()).Should().ContainSingle(o => o.Id == orphan.Id);

            var result = await sut.PurgeAsync([orphan.Id], null);

            result.DeletedFunctions.Should().Be(1);
            (await _db.Set<MenuItem>().AnyAsync()).Should().BeFalse("頁面與空的模組區塊須一併刪除");
            (await _db.Set<ControllerMetadata>().Select(m => m.ModuleName).ToListAsync()).Should().Equal("SGS.Modules.Disabled");
        }
        finally
        {
            FunctionStatusRules.UnmarkModuleRemoved(removed);
        }
    }

    [Fact]
    public async Task MVC動作清單為空_不判定任何孤兒()
    {
        AddRow("Mod", "GoneController", "Run");
        _actions.ActionDescriptors.Returns(new ActionDescriptorCollection([], 1));

        var result = await CreateSut().GetOrphansAsync();

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task 清除_刪除功能列與選單頁面節點並寫稽核_且重新驗證不信任用戶端()
    {
        var orphan = AddRow("Mod", "GoneController", "Run");
        var live = AddRow("Mod", LiveName, "Keep", active: false); // 非孤兒，卻被用戶端送上來
        var node = new MenuItem
        {
            Id = Guid.NewGuid(), ControllerId = orphan.Id, Key = "MOD.GONE.RUN", DisplayName = "Run",
            Type = MenuType.Page, ModuleName = "Mod"
        };
        _db.Set<MenuItem>().Add(node);
        _db.SaveChanges();

        var result = await CreateSut().PurgeAsync([orphan.Id, live.Id, Guid.NewGuid()], "10.0.0.1");

        result.DeletedFunctions.Should().Be(1);
        result.DeletedMenuNodes.Should().Be(1);
        result.SkippedIds.Should().Contain(live.Id).And.HaveCount(2);
        result.UnreferencedPermissionKeys.Should().ContainSingle(k => k == orphan.PermissionKey);

        (await _db.Set<ControllerMetadata>().AnyAsync(m => m.Id == orphan.Id)).Should().BeFalse();
        (await _db.Set<ControllerMetadata>().AnyAsync(m => m.Id == live.Id)).Should().BeTrue();
        (await _db.Set<MenuItem>().AnyAsync(m => m.Id == node.Id)).Should().BeFalse();

        var log = await _db.Set<FunctionStatusLog>().SingleAsync();
        log.ControllerMetadataId.Should().Be(orphan.Id);
        log.ClientIp.Should().Be("10.0.0.1");
        log.ActorName.Should().Be("admin");
        await _notifier.Received(1).BroadcastAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task 清除_選單節點仍有子節點時略過該功能()
    {
        var orphan = AddRow("Mod", "GoneController", "Run");
        var node = new MenuItem
        {
            Id = Guid.NewGuid(), ControllerId = orphan.Id, Key = "MOD.GONE.RUN", DisplayName = "Run",
            Type = MenuType.Page, ModuleName = "Mod"
        };
        var child = new MenuItem
        {
            Id = Guid.NewGuid(), ParentId = node.Id, Key = "MOD.GONE.CHILD", DisplayName = "Child",
            Type = MenuType.Page, ModuleName = "Mod"
        };
        _db.Set<MenuItem>().AddRange(node, child);
        _db.SaveChanges();

        var result = await CreateSut().PurgeAsync([orphan.Id], null);

        result.DeletedFunctions.Should().Be(0);
        result.SkippedIds.Should().Contain(orphan.Id);
        (await _db.Set<ControllerMetadata>().AnyAsync(m => m.Id == orphan.Id)).Should().BeTrue();
    }

    private MenuItem AddMenu(string key, MenuType type, string module, MenuItem? parent = null, Guid? controllerId = null)
    {
        var node = new MenuItem { Id = Guid.NewGuid(), Key = key, DisplayName = key, Type = type, ModuleName = module, ParentId = parent?.Id, ControllerId = controllerId };
        _db.Set<MenuItem>().Add(node);
        _db.SaveChanges();
        return node;
    }

    [Fact]
    public async Task 清除_已卸載模組的區塊群組與清空的標題一併刪除_並寫稽核()
    {
        const string module = "SGS.Modules.WFL";
        var orphan = AddRow(module, "GoneController", "Run");
        var label = AddMenu("LBL_流程", MenuType.Label, "System");
        var section = AddMenu("SEC_WFL", MenuType.Section, module, label);
        var group = AddMenu("GRP_WFL", MenuType.Group, module, section);
        AddMenu("WFL.RUN", MenuType.Page, module, group, orphan.Id);
        AddMenu("LBL_空標題", MenuType.Label, "System");
        AddMenu("SEC_LOG", MenuType.Section, "SGS.Modules.LOG");

        var result = await CreateSut().PurgeAsync([orphan.Id], "10.0.0.1");

        result.DeletedMenuNodes.Should().Be(4);
        (await _db.Set<MenuItem>().Select(m => m.Key).ToListAsync()).Should().BeEquivalentTo("LBL_空標題", "SEC_LOG");
        (await _db.Set<FunctionStatusLog>().Where(l => l.ActionName == "MenuItem").Select(l => l.ControllerName).ToListAsync())
            .Should().BeEquivalentTo("LBL_流程", "SEC_WFL", "GRP_WFL");
    }

    [Fact]
    public async Task 清除_容器仍有其他節點或模組仍安裝時保留()
    {
        var uninstalled = AddRow("SGS.Modules.WFL", "GoneController", "Run");
        var installed = AddRow("SGS.Modules.LOG", "GoneController", "Old");
        var section = AddMenu("SEC_WFL", MenuType.Section, "SGS.Modules.WFL");
        AddMenu("WFL.RUN", MenuType.Page, "SGS.Modules.WFL", section, uninstalled.Id);
        AddMenu("CUSTOM", MenuType.Page, "System", section);
        var logSection = AddMenu("SEC_LOG", MenuType.Section, "SGS.Modules.LOG");
        AddMenu("LOG.OLD", MenuType.Page, "SGS.Modules.LOG", logSection, installed.Id);

        await CreateSut().PurgeAsync([uninstalled.Id, installed.Id], null);

        (await _db.Set<MenuItem>().Select(m => m.Key).ToListAsync()).Should().BeEquivalentTo("SEC_WFL", "CUSTOM", "SEC_LOG");
    }

    [Fact]
    public async Task 清除_空清單或超過上限_丟出ArgumentException()
    {
        var sut = CreateSut();

        await sut.Invoking(s => s.PurgeAsync([], null)).Should().ThrowAsync<ArgumentException>();
        await sut.Invoking(s => s.PurgeAsync(Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList(), null))
            .Should().ThrowAsync<ArgumentException>();
    }
}
