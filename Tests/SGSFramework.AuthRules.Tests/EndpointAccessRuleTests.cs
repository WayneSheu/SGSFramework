using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SGSFramework.AuthTokenBucket.Attributes;
using SGSFramework.AuthTokenBucket.RuleEngine.Abstractions;
using SGSFramework.AuthTokenBucket.RuleEngine.Rules.Laboratory;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.Entities.ReportCategories;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.Abstractions.Permissions.Contract;
using SGSFramework.Core.Abstractions.ReportAccess;
using SGSFramework.Core.Rules;
using SGSFramework.RuleEngine;
using Xunit;

namespace SGSFramework.AuthRules.Tests;

internal sealed class FakeProvider(params RuleSnapshot[] rules) : IRuleSnapshotProvider
{
    public IReadOnlyList<RuleSnapshot> GetActiveRules() => rules;
}

internal sealed class FakeCurrentUser(bool isAdmin = false) : ICurrentUserService
{
    public string? UserId => Guid.Empty.ToString();
    public Guid UserGuid => Guid.Empty;
    public string? UserName => "tester";
    public string? Email => null;
    public string? TenantId => null;
    public bool IsAuthenticated => true;
    public bool IsAdmin => isAdmin;
    public IReadOnlyList<string> Roles => [];
    public IReadOnlyList<string> Permissions => [];
    public string? GetClaimValue(string claimType) => null;
    public bool HasPermission(string permissionKey) => false;
    public Task<HashSet<string>> GetUserPermissionsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new HashSet<string>());
}

internal sealed class FakeLabAccess(bool hasAccess = true) : ILaboratoryAccessService
{
    public Task<bool> ValidateUserLaboratoryAccessAsync(Guid userId, Guid laboratoryId, CancellationToken cancellationToken = default) => Task.FromResult(hasAccess);
    public Task<bool> ValidateLaboratoryCategoryAsync(Guid laboratoryId, string[] allowedCategories, CancellationToken cancellationToken = default) => Task.FromResult(true);
}

internal sealed class FakeMetadata(LaboratoryMetadataDto? meta) : ILaboratoryMetadataProvider
{
    public Task<LaboratoryMetadataDto?> GetLaboratoryMetadataAsync(int labId, CancellationToken cancellationToken = default) => Task.FromResult(meta);
    public Task<LaboratoryMetadataDto?> GetLaboratoryMetadataAsync(Guid tenantLabId, CancellationToken cancellationToken = default) => Task.FromResult(meta);
}

internal sealed class FakeReportAccess(ReportAccessSubject? subject) : IReportAccessAuthorizationService
{
    public Task<ReportAccessDecision> AuthorizeAsync(ClaimsPrincipal user, ReportAccessContext context, ReportActions action, CancellationToken cancellationToken = default) =>
        Task.FromResult(ReportAccessDecision.Deny("not used"));
    public Task<ReportAccessSubject?> GetSubjectAsync(ClaimsPrincipal user, Guid tenantLabId, CancellationToken cancellationToken = default) => Task.FromResult(subject);
    public Task<bool> HasCategoryActionAsync(ClaimsPrincipal user, Guid tenantLabId, IReadOnlyCollection<string> categoryCodes, ReportActions action, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}

public class RequireAttributeArgumentTests
{
    private static object[] Args(Microsoft.AspNetCore.Mvc.TypeFilterAttribute a) => a.Arguments!;

    [Fact]
    public void RequireLaboratory_Legacy_Has_Empty_RuleKey_And_Categories()
    {
        var a = new RequireLaboratoryAttribute("ME");
        Args(a).Should().HaveCount(4);
        ((string[])Args(a)[0]).Should().BeEquivalentTo(["ME"]);
        Args(a)[3].Should().Be(string.Empty);
    }

    [Fact]
    public void RequireLaboratory_RuleKey_Rebuilds_Arguments()
    {
        var a = new RequireLaboratoryAttribute { RuleKey = "ORG.X" };
        ((string[])Args(a)[0]).Should().BeEmpty();
        Args(a)[3].Should().Be("ORG.X");
    }

    [Fact]
    public void RequireReportCategory_Legacy_And_RuleKey()
    {
        var legacy = new RequireReportCategoryAttribute("ENV", "CARBON");
        ((string[])Args(legacy)[0]).Should().BeEquivalentTo(["ENV", "CARBON"]);
        Args(legacy)[1].Should().Be(LabAuthRuleKind.ReportCategory);
        Args(legacy)[2].Should().Be(ReportActions.View);
        Args(legacy)[3].Should().Be(string.Empty);

        var byRule = new RequireReportCategoryAttribute(ReportActions.Edit) { RuleKey = "ORG.Y" };
        ((string[])Args(byRule)[0]).Should().BeEmpty();
        Args(byRule)[2].Should().Be(ReportActions.Edit);
        Args(byRule)[3].Should().Be("ORG.Y");
    }
}

public class EndpointAccessRuleTests
{
    private const string Key = "ORG.MELABORATORYREPORT";
    private static readonly Guid LabId = Guid.NewGuid();

    private static readonly string MeCondition =
        "target.IsActive && (target.Category == \"ME\" || target.DepartmentCode == \"ME\" || (target.Code != null && target.Code.StartsWith(\"ME\")))";

    private static RuleSnapshot Access(string cond, FieldAccessLevel level = FieldAccessLevel.Allow, string? msg = null) => new()
    {
        Domain = RuleDomain.EndpointAccess, Kind = RuleKind.Access, TargetEntity = nameof(LaboratoryContext), FieldName = Key,
        RoleName = "GlobalPolicy", ConditionExpr = cond, ReadAccess = level,
        OutputPayload = msg is null ? null : "{\"errorMessage\":\"" + msg + "\"}"
    };

    private static IServiceProvider Engine(params RuleSnapshot[] rules) =>
        new ServiceCollection().AddSingleton<IRuleEngine>(new DynamicRuleEngine(new FakeProvider(rules))).BuildServiceProvider();

    private static LabAuthContext Ctx(string? ruleKey, LabAuthRuleKind kind = LabAuthRuleKind.LaboratoryCategory) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "R")], "t")),
        UserId = Guid.NewGuid(),
        TargetLabId = LabId,
        Kind = kind,
        RuleKey = ruleKey
    };

    private static EndpointAccessRule Rule(IServiceProvider sp, LaboratoryMetadataDto? meta, bool access = true) =>
        new(new FakeLabAccess(access), new FakeMetadata(meta), sp, new FakeCurrentUser());

    private static LaboratoryMetadataDto Lab(string? cat, string? code = null, bool active = true) => new(1, LabId, cat, null, code, active);

    [Fact]
    public async Task Without_RuleKey_Or_Other_Kind_It_Is_Skipped()
    {
        var rule = Rule(Engine(), Lab("ME"));
        (await rule.EvaluateAsync(Ctx(null))).IsPassed.Should().BeTrue();
        (await rule.EvaluateAsync(Ctx(Key, LabAuthRuleKind.ReportCategory))).IsPassed.Should().BeTrue();
    }

    [Fact]
    public async Task No_Rules_For_Key_Fails_Closed()
    {
        var rule = Rule(Engine(), Lab("ME"));
        var (passed, message) = await rule.EvaluateAsync(Ctx(Key));
        passed.Should().BeFalse();
        message.Should().Contain("尚未設定");
    }

    [Fact]
    public async Task Missing_Engine_Fails_Closed()
    {
        var rule = Rule(new ServiceCollection().BuildServiceProvider(), Lab("ME"));
        (await rule.EvaluateAsync(Ctx(Key))).IsPassed.Should().BeFalse();
    }

    [Fact]
    public async Task Rule_Allows_ME_And_Denies_SL_With_Rule_Message()
    {
        var sp = Engine(Access(MeCondition, msg: "類別不符"));
        (await Rule(sp, Lab("ME")).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeTrue();

        var (passed, message) = await Rule(sp, Lab("SL", "SL-01")).EvaluateAsync(Ctx(Key));
        passed.Should().BeFalse();
        message.Should().Be("類別不符");
    }

    [Fact]
    public async Task No_Lab_Access_Or_No_Metadata_Is_Denied()
    {
        var sp = Engine(Access("true"));
        (await Rule(sp, Lab("ME"), access: false).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeFalse();
        (await Rule(sp, null).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeFalse();
    }
}

public class ReportCategoryAccessRuleTests
{
    private const string Key = "ORG.MELABORATORYREPORT.CATEGORY";
    private static readonly Guid LabId = Guid.NewGuid();

    private static readonly string Condition =
        "target.IsSuperAdmin || target.AuthorizedCategories.Contains(\"ENV\") || target.AuthorizedCategories.Contains(\"ISO14064\") || target.AuthorizedCategories.Contains(\"CARBON\")";

    private static RuleSnapshot Access(string cond, string? msg = null) => new()
    {
        Domain = RuleDomain.EndpointAccess, Kind = RuleKind.Access, TargetEntity = nameof(ReportCategoryAccessContext), FieldName = Key,
        RoleName = "GlobalPolicy", ConditionExpr = cond, ReadAccess = FieldAccessLevel.Allow,
        OutputPayload = msg is null ? null : "{\"errorMessage\":\"" + msg + "\"}"
    };

    private static IServiceProvider Engine(params RuleSnapshot[] rules) =>
        new ServiceCollection().AddSingleton<IRuleEngine>(new DynamicRuleEngine(new FakeProvider(rules))).BuildServiceProvider();

    private static LabAuthContext Ctx(string? ruleKey, ReportActions action = ReportActions.View) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity("t")),
        UserId = Guid.NewGuid(),
        TargetLabId = LabId,
        Kind = LabAuthRuleKind.ReportCategory,
        RequiredAction = action,
        RuleKey = ruleKey
    };

    private static ReportAccessSubject Subject(bool superAdmin = false, string[]? labCats = null, params EffectiveReportGrant[] grants) => new()
    {
        UserId = Guid.NewGuid(), TenantLabId = LabId, IsSuperAdmin = superAdmin, IsLabMember = true,
        LabCategoryCodes = labCats ?? ["env", "FOOD"], Grants = grants
    };

    private static ReportCategoryAccessRule Rule(IServiceProvider sp, ReportAccessSubject? subject) =>
        new(new FakeReportAccess(subject), sp, new FakeCurrentUser());

    private static EffectiveReportGrant Grant(string cat, ReportActions actions = ReportActions.View) =>
        new(cat, null, actions, ReportDataScope.Lab, ConfidentialityLevel.Normal);

    [Fact]
    public async Task Without_RuleKey_It_Is_Skipped() =>
        (await Rule(Engine(), Subject()).EvaluateAsync(Ctx(null))).IsPassed.Should().BeTrue();

    [Fact]
    public async Task No_Rules_Or_No_Subject_Fails_Closed()
    {
        (await Rule(Engine(), Subject()).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeFalse();
        (await Rule(Engine(Access(Condition)), null).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeFalse();
    }

    [Fact]
    public async Task Category_With_Grant_And_Lab_Support_Passes_Case_Insensitively()
    {
        // 實驗室承作 "env"（小寫）、授權 "ENV"，規則寫 "ENV"：不分大小寫仍通過
        var sp = Engine(Access(Condition));
        (await Rule(sp, Subject(grants: Grant("ENV"))).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeTrue();
    }

    [Fact]
    public async Task Missing_Grant_Or_Lab_Support_Or_Other_Action_Is_Denied_With_Message()
    {
        var sp = Engine(Access(Condition, "無授權"));

        var noGrant = await Rule(sp, Subject()).EvaluateAsync(Ctx(Key));
        noGrant.IsPassed.Should().BeFalse();
        noGrant.ErrorMessage.Should().Be("無授權");

        // 有授權但實驗室未承作該類別
        (await Rule(sp, Subject(labCats: ["FOOD"], grants: Grant("ENV"))).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeFalse();

        // 授權只含 View，端點要求 Edit
        (await Rule(sp, Subject(grants: Grant("ENV", ReportActions.View))).EvaluateAsync(Ctx(Key, ReportActions.Edit))).IsPassed.Should().BeFalse();
    }

    [Fact]
    public async Task Super_Admin_Passes_Via_Rule()
    {
        var sp = Engine(Access(Condition));
        (await Rule(sp, Subject(superAdmin: true)).EvaluateAsync(Ctx(Key))).IsPassed.Should().BeTrue();
    }
}
