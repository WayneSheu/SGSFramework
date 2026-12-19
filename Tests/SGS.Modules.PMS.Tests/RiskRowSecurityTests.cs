using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SGS.Modules.PMS.Application.Contracts;
using SGS.Modules.PMS.Application.Services;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Rules;
using SGSFramework.RuleEngine;
using Xunit;

namespace SGS.Modules.PMS.Tests;

/// <summary>
/// PMS 風險列級安全（RUL 動態規則引擎擴充示範）：
/// 「風險檢視者僅能查看自己負責的風險」Row 規則之運算式白名單驗證，以及 RiskService 的列級過濾整合。
/// </summary>
public class RiskRowSecurityTests
{
    private const string ViewerRole = "風險檢視者";
    private const string RiskOwnerOnlyExpr = "row.OwnerUserId == user.UserGuid || user.IsAdmin";

    private sealed class FakeCurrentUser(string? userId, IReadOnlyList<string> roles, bool isAdmin = false) : ICurrentUserService
    {
        public string? UserId => userId;
        public Guid UserGuid => Guid.TryParse(userId, out var g) ? g : Guid.Empty;
        public string? UserName => null;
        public string? Email => null;
        public string? TenantId => null;
        public bool IsAuthenticated => userId is not null;
        public bool IsAdmin => isAdmin;
        public IReadOnlyList<string> Roles => roles;
        public IReadOnlyList<string> Permissions => [];
        public string? GetClaimValue(string claimType) => null;
        public bool HasPermission(string permissionKey) => false;
        public Task<HashSet<string>> GetUserPermissionsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new HashSet<string>());
    }

    private sealed class FixedSnapshotProvider(params RuleSnapshot[] rules) : IRuleSnapshotProvider
    {
        public IReadOnlyList<RuleSnapshot> GetActiveRules() => rules;
    }

    /// <summary>與 RuleSeeder.RiskOwnerOnlyName 種子規則一致的快照。</summary>
    private static RuleSnapshot RiskOwnerOnlyRule() => new()
    {
        Id = 1,
        Name = "風險檢視者僅能查看自己負責的風險",
        Version = 1,
        Domain = RuleDomain.Permission,
        Kind = RuleKind.Row,
        TargetEntity = "RiskItem",
        RoleName = ViewerRole,
        ConditionExpr = RiskOwnerOnlyExpr,
        ReadAccess = FieldAccessLevel.Allow,
        WriteAccess = FieldAccessLevel.Allow,
        Priority = 100
    };

    private sealed record Env(PMSDbContext Db, Guid ProjectId, Guid ViewerId, Guid PmId, Guid OwnRiskId, Guid OtherRiskId);

    private static async Task<Env> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<PMSDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        var db = new PMSDbContext(options);

        var projectId = Guid.NewGuid();
        var viewerId = Guid.NewGuid();
        var pmId = Guid.NewGuid();
        var ownRiskId = Guid.NewGuid();
        var otherRiskId = Guid.NewGuid();

        var project = new Project
        {
            Id = projectId, Code = "PRJ", Name = "測試專案", PmUserId = pmId, TechLeadUserId = pmId,
            CreatedBy = "seed", RowVersion = [1, 2, 3, 4, 5, 6, 7, 8]
        };
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = projectId, UserId = pmId, RaciRole = RaciRole.Pm, CreatedBy = "seed" });
        project.Members.Add(new ProjectMember { Id = Guid.NewGuid(), ProjectId = projectId, UserId = viewerId, RaciRole = RaciRole.Be, CreatedBy = "seed" });
        db.Projects.Add(project);

        db.RiskItems.Add(new RiskItem { Id = ownRiskId, ProjectId = projectId, Title = "檢視者負責的風險", Level = RiskLevel.High, Status = RiskStatus.Open, OwnerUserId = viewerId, CreatedBy = "seed", RowVersion = [1] });
        db.RiskItems.Add(new RiskItem { Id = otherRiskId, ProjectId = projectId, Title = "PM 負責的風險", Level = RiskLevel.Low, Status = RiskStatus.Open, OwnerUserId = pmId, CreatedBy = "seed", RowVersion = [1] });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        return new Env(db, projectId, viewerId, pmId, ownRiskId, otherRiskId);
    }

    private static RiskService BuildService(Env env, ICurrentUserService user, params RuleSnapshot[] rules) =>
        new(env.Db, TimeProvider.System, new DynamicRuleEngine(new FixedSnapshotProvider(rules)), user);

    [Fact]
    public void Seeded_Expression_Passes_Whitelist_For_RiskItem()
    {
        var catalog = new RuleTargetCatalog().Register(typeof(RiskItem));
        new RuleExpressionValidator(catalog)
            .Validate("RiskItem", RuleKind.Row, RiskOwnerOnlyExpr)
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Viewer_Role_Only_Sees_Own_Risks()
    {
        var env = await CreateAsync();
        var svc = BuildService(env, new FakeCurrentUser(env.ViewerId.ToString(), [ViewerRole]), RiskOwnerOnlyRule());

        var result = await svc.SearchAsync(env.ViewerId, new RiskSearchRequest { Filter = new RiskSearchFilter() }, default);

        result.TotalCount.Should().Be(1);
        result.Items.Should().ContainSingle(i => i.Id == env.OwnRiskId);
    }

    [Fact]
    public async Task Viewer_Role_Cannot_Load_Other_Risk()
    {
        var env = await CreateAsync();
        var svc = BuildService(env, new FakeCurrentUser(env.ViewerId.ToString(), [ViewerRole]), RiskOwnerOnlyRule());

        var other = await svc.GetAsync(env.ViewerId, env.OtherRiskId, default);
        other.IsSuccess.Should().BeFalse();

        var own = await svc.GetAsync(env.ViewerId, env.OwnRiskId, default);
        own.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task User_Without_Role_Sees_All_Project_Risks()
    {
        var env = await CreateAsync();
        // 未具「風險檢視者」角色：無命中之 Row 規則，維持原有專案成員過濾行為
        var svc = BuildService(env, new FakeCurrentUser(env.ViewerId.ToString(), ["LabOperator"]), RiskOwnerOnlyRule());

        var result = await svc.SearchAsync(env.ViewerId, new RiskSearchRequest { Filter = new RiskSearchFilter() }, default);

        result.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task Admin_Bypasses_Row_Rule()
    {
        var env = await CreateAsync();
        var svc = BuildService(env, new FakeCurrentUser(env.ViewerId.ToString(), [ViewerRole], isAdmin: true), RiskOwnerOnlyRule());

        var result = await svc.SearchAsync(env.ViewerId, new RiskSearchRequest { Filter = new RiskSearchFilter() }, default);

        result.TotalCount.Should().Be(2);
    }
}