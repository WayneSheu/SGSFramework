using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Queries.Menuitems;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.DbContexts;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.DTOs;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>導覽選單為空時的原因說明</summary>
public sealed class EmptyMenuReasonTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid PrimaryLab = Guid.NewGuid();
    private static readonly Guid OtherLab = Guid.NewGuid();

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options), ITokenDbContext
    {
        public DbSet<UserRefreshToken> UserRefreshTokens { get; set; } = null!;
        public DbSet<RemediationTicket> RemediationTickets { get; set; } = null!;
        public DbSet<MenuItem> MenuItems { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Ignore<UserRefreshToken>();
            modelBuilder.Ignore<RemediationTicket>();
            modelBuilder.Ignore<MenuItem>();
            modelBuilder.Entity<ApplicationUser>();
            modelBuilder.Entity<ApplicationRole>();
            modelBuilder.Entity<IdentityUserRole<Guid>>().HasKey(x => new { x.UserId, x.RoleId });
        }
    }

    private static ApplicationRole Role(Action<ApplicationRole>? configure = null)
    {
        var role = new ApplicationRole { Id = Guid.NewGuid(), Name = "測試角色", Status = RoleStatus.Active, ScopeType = RoleScopeType.Global };
        configure?.Invoke(role);
        return role;
    }

    private static AccessibleLabDto Lab(Guid id, string name, bool primary) => new()
    {
        LabId = 1, TenantLabId = id, LabCode = name, LabName = name, Path = "/", HierarchyLevel = 2, IsPrimary = primary
    };

    private static async Task<EmptyMenuReasonDto> ReasonAsync(
        ApplicationRole? role = null, bool hasLab = true, bool roleEffective = false, string[]? permissions = null, Guid? requestedLab = null)
    {
        await using var db = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Add(new ApplicationUser { Id = UserId, UserName = "u" });
        if (role is not null) db.AddRange(role, new IdentityUserRole<Guid> { UserId = UserId, RoleId = role.Id });
        await db.SaveChangesAsync();

        var current = Substitute.For<ICurrentUserService>();
        current.UserId.Returns(UserId.ToString());
        var scope = Substitute.For<IUserRuntimeScopeService>();
        scope.GetAccessibleLabsAsync(UserId.ToString(), Arg.Any<CancellationToken>())
            .Returns(hasLab ? [Lab(OtherLab, "其他", false), Lab(PrimaryLab, "主要", true)] : []);
        scope.GetUserPermissionsAsync(UserId.ToString(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns(permissions ?? []);
        var provider = Substitute.For<IRoleEffectivePermissionProvider>();
        provider.GetEffectiveRoleIdsAsync(Arg.Any<ApplicationUser>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(roleEffective && role is not null ? [role.Id] : []);
        var http = new DefaultHttpContext();
        if (requestedLab is { } labId) http.Request.Headers["X-Lab-Id"] = labId.ToString();

        var result = await new GetEmptyMenuReasonQueryHandler(db, current, scope, provider,
            new HttpContextAccessor { HttpContext = http }, TimeProvider.System).Handle(new GetEmptyMenuReasonQuery(), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        return result.Value;
    }

    [Fact]
    public async Task 稽核角色無有效指派_說明需稽核指派與所在實驗室()
    {
        var reason = await ReasonAsync(Role(r => r.RequiresAuditAssignment = true));

        reason.Code.Should().Be(EmptyMenuReasonCodes.AuditNotAssigned);
        reason.Message.Should().Contain("測試角色").And.Contain("主要");
    }

    [Fact]
    public async Task 實驗室專屬角色不適用目前實驗室()
    {
        var reason = await ReasonAsync(Role(r => r.ScopeType = RoleScopeType.LabScoped), requestedLab: OtherLab);

        reason.Code.Should().Be(EmptyMenuReasonCodes.RoleNotInLab);
        reason.Message.Should().Contain("其他");
    }

    [Fact]
    public async Task 請求無權存取的實驗室_以主要實驗室說明() =>
        (await ReasonAsync(Role(r => r.RequiresAuditAssignment = true), requestedLab: Guid.NewGuid())).Message.Should().Contain("主要");

    [Fact]
    public async Task 停用的稽核角色_說明角色未生效而非缺少指派() =>
        (await ReasonAsync(Role(r => { r.RequiresAuditAssignment = true; r.Status = RoleStatus.Disabled; }))).Code
            .Should().Be(EmptyMenuReasonCodes.RoleNotEffective);

    [Fact]
    public async Task 角色已過期_說明角色未生效() =>
        (await ReasonAsync(Role(r => r.EffectiveTo = DateTimeOffset.UtcNow.AddDays(-1)))).Code.Should().Be(EmptyMenuReasonCodes.RoleNotEffective);

    [Fact]
    public async Task 沒有實驗室() => (await ReasonAsync(Role(), hasLab: false)).Code.Should().Be(EmptyMenuReasonCodes.NoLab);

    [Fact]
    public async Task 沒有角色() => (await ReasonAsync()).Code.Should().Be(EmptyMenuReasonCodes.NoRole);

    [Fact]
    public async Task 角色生效但沒有可見頁面() =>
        (await ReasonAsync(Role(), roleEffective: true)).Code.Should().Be(EmptyMenuReasonCodes.NoVisiblePage);

    [Fact]
    public async Task 僅有直接權限但沒有可見頁面() =>
        (await ReasonAsync(permissions: ["X.Y.READ"])).Code.Should().Be(EmptyMenuReasonCodes.NoVisiblePage);
}
