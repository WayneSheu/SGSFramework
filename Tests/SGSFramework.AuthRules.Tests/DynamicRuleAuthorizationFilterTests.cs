using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Filters;
using SGSFramework.AuthTokenBucket.RuleEngine.Abstractions;
using SGSFramework.AuthTokenBucket.RuleEngine.Rules.Laboratory;
using SGSFramework.Core.DTOs;
using SGSFramework.Core.Abstractions.Entities.ReportCategories;
using Xunit;

namespace SGSFramework.AuthRules.Tests;

/// <summary>未切換實驗室（沒有 X-Lab-Id、Token 無實驗室宣告）時，過濾器應回退到使用者主要實驗室。</summary>
public class DynamicRuleAuthorizationFilterTests
{
    private sealed class FakeScope(Guid? primary) : IUserRuntimeScopeService
    {
        public Task<Guid?> GetPrimaryLabIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(primary);
        public Task<UserPermissionProfileDto> InitializeUserScopeAsync(string userId, string? requestedLabId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SwitchLabResultDto> SwitchLaboratoryWithFallbackAsync(string userId, Guid? targetLabId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UserPermissionProfileDto?> SwitchLaboratoryAsync(string userId, Guid targetLabId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<string>> GetUserPermissionsAsync(string userId, Guid? activeLabId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ValidateRuntimePermissionAsync(string userId, Guid activeLabId, Guid controllerId, int bitPosition, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ValidateRuntimePermissionAsync(string userId, Guid activeLabId, string module, int bitPosition, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<List<AccessibleLabDto>> GetAccessibleLabsAsync(string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingRule : ILabAuthorizationRule
    {
        public Guid? SeenLabId { get; private set; }
        public int ExecutionOrder => 1;

        public Task<(bool IsPassed, string ErrorMessage)> EvaluateAsync(LabAuthContext context, CancellationToken cancellationToken = default)
        {
            SeenLabId = context.TargetLabId;
            return Task.FromResult((true, string.Empty));
        }
    }

    private static (AuthorizationFilterContext Context, DefaultHttpContext Http) Ctx(string? labHeader = null)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "t"))
        };
        if (labHeader is not null) http.Request.Headers["X-Lab-Id"] = labHeader;

        var ctx = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
        return (ctx, http);
    }

    private static DynamicRuleAuthorizationFilter Filter(RecordingRule rule, Guid? primary) =>
        new(NullLogger<DynamicRuleAuthorizationFilter>.Instance,
            new LaboratoryRuleEngine(NullLogger<LaboratoryRuleEngine>.Instance, [rule]),
            new FakeScope(primary), [], LabAuthRuleKind.LaboratoryCategory, ReportActions.View, string.Empty);

    [Fact]
    public async Task Header_Lab_Is_Used_When_Present()
    {
        var header = Guid.NewGuid();
        var rule = new RecordingRule();
        var (ctx, http) = Ctx(header.ToString());

        await Filter(rule, Guid.NewGuid()).OnAuthorizationAsync(ctx);

        ctx.Result.Should().BeNull();
        rule.SeenLabId.Should().Be(header);
        http.Items["TenantLabId"].Should().Be(header.ToString());
    }

    [Fact]
    public async Task Falls_Back_To_Primary_Lab_Without_Header_Or_Claim_And_Publishes_It()
    {
        var primary = Guid.NewGuid();
        var rule = new RecordingRule();
        var (ctx, http) = Ctx();

        await Filter(rule, primary).OnAuthorizationAsync(ctx);

        ctx.Result.Should().BeNull();
        rule.SeenLabId.Should().Be(primary);
        http.Items["TenantLabId"].Should().Be(primary.ToString());
    }

    [Fact]
    public async Task Returns_BadRequest_When_No_Lab_Can_Be_Resolved()
    {
        var rule = new RecordingRule();
        var (ctx, _) = Ctx();

        await Filter(rule, null).OnAuthorizationAsync(ctx);

        ctx.Result.Should().BeOfType<BadRequestObjectResult>();
        rule.SeenLabId.Should().BeNull();
    }
}
