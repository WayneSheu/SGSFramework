using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Controllers.V1.DTOs.PermissionTree;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Permissions.Entities;
using SGSFramework.Core.Abstractions.Permissions.Identities;
using SGSFramework.Core.Abstractions.Strategies;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>已卸載模組的權限不顯示於權限樹，但既有授權不因儲存而遺失</summary>
public sealed class UninstalledModulePermissionTests
{
    private const string Installed = "SGS.Modules.ORG";
    private const string Removed = "SGS.Modules.WFL";
    private static readonly HashSet<string> InstalledModules = new(StringComparer.OrdinalIgnoreCase) { Installed };

    private static PermissionFunctionDto Function(string module, string name) => new() { ModuleName = module, FunctionName = name };

    [Fact]
    public void 模組節點_未安裝者移除_已安裝者保留()
    {
        var tree = new List<PermissionModuleDto>
        {
            new() { ModuleName = Installed, Functions = [Function(Installed, "Lab")] },
            new() { ModuleName = Removed, Functions = [Function(Removed, "Definition")] }
        };

        PermissionTreeFilter.KeepInstalled(tree, InstalledModules).Should().ContainSingle(m => m.ModuleName == Installed);
    }

    [Fact]
    public void 選單節點混合多個模組_只移除未安裝模組的功能_且不改動快取物件()
    {
        // 選單檢視的節點名稱是選單鍵，不是模組名稱
        var tree = new List<PermissionModuleDto>
        {
            new() { ModuleName = "GROUP.MIXED", ModuleTitle = "混合", SectionTitle = "區段", MenuItemCount = 2, Functions = [Function(Installed, "Lab"), Function(Removed, "Definition")] },
            new() { ModuleName = "GROUP.WFL", Functions = [Function(Removed, "Process")] }
        };

        var result = PermissionTreeFilter.KeepInstalled(tree, InstalledModules);

        var node = result.Should().ContainSingle().Subject;
        node.Functions.Should().ContainSingle(f => f.FunctionName == "Lab");
        node.Should().BeEquivalentTo(new { ModuleName = "GROUP.MIXED", ModuleTitle = "混合", SectionTitle = "區段", MenuItemCount = 2 });
        tree[0].Functions.Should().HaveCount(2, "來源是共用快取，重新安裝模組後須能再顯示");
    }

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options), ITokenDbContext
    {
        public DbSet<UserRefreshToken> UserRefreshTokens { get; set; } = null!;
        public DbSet<RemediationTicket> RemediationTickets { get; set; } = null!;
        public DbSet<MenuItem> MenuItems { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Ignore<UserRefreshToken>();
            modelBuilder.Ignore<RemediationTicket>();
            modelBuilder.ApplyConfiguration(new MenuItemConfiguration());
            modelBuilder.ApplyConfiguration(new PermissionConfiguration());
            modelBuilder.ApplyConfiguration(new UserLabMappingConfiguration());
            modelBuilder.ApplyConfiguration(new UserLabPermissionConfiguration());
        }
    }

    private static async Task<long> SaveLabMaskAsync(string module, long existing, long requested)
    {
        await using var db = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var userId = Guid.NewGuid();
        var tenantLabId = Guid.NewGuid();
        db.Add(new PermissionMetadata { ModuleName = module, ControllerName = "SampleController", ActionName = "Get", PermissionKey = "MOD.SAMPLE.READ", BitPosition = 0 });
        db.Add(UserLabMapping.CreatePrimary(userId, 1, tenantLabId));
        db.Add(UserLabPermission.Create(userId, 1, tenantLabId, "MOD.SAMPLE", existing, "seed"));
        await db.SaveChangesAsync();

        var status = Substitute.For<IModuleStatusReader>();
        status.GetInstalledModuleNamesAsync(Arg.Any<CancellationToken>()).Returns(InstalledModules);
        status.GetUnassignablePermissionKeysAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<string, string>());
        var strategy = Substitute.For<ILabPermissionStrategy>();
        strategy.AppliesTo(Arg.Any<bool>()).Returns(true);
        strategy.ValidateAndFilterMaskAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(c => c.ArgAt<long>(0));

        await new UserLabPermissionAssignmentService(db, [strategy], status, NullLogger<UserLabPermissionAssignmentService>.Instance)
            .AssignOrUpdateLabPermissionAsync(userId, 1, "MOD.SAMPLE", requested, "admin");

        db.ChangeTracker.Clear();
        return (await db.Set<UserLabPermission>().SingleAsync()).Bitmask;
    }

    [Fact]
    public async Task 實驗室專屬授權_模組未安裝_送出清除時保留原授權() =>
        (await SaveLabMaskAsync(Removed, existing: 5, requested: 0)).Should().Be(5);

    [Fact]
    public async Task 實驗室專屬授權_模組已安裝_仍可取消() =>
        (await SaveLabMaskAsync(Installed, existing: 5, requested: 0)).Should().Be(0);
}
