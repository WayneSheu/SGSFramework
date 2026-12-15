using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.Controller;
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

    [Fact]
    public async Task 清除_空清單或超過上限_丟出ArgumentException()
    {
        var sut = CreateSut();

        await sut.Invoking(s => s.PurgeAsync([], null)).Should().ThrowAsync<ArgumentException>();
        await sut.Invoking(s => s.PurgeAsync(Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList(), null))
            .Should().ThrowAsync<ArgumentException>();
    }
}
