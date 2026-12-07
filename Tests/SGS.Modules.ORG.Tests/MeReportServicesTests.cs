using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.ORG.Application.Extensions;
using SGS.Modules.ORG.Application.Reports.Dtos;
using SGS.Modules.ORG.Application.Services;
using SGSFramework.ReportEngine.Abstractions;
using SGSFramework.ReportEngine.Extensions;
using SGSFramework.ReportEngine.Security;
using Xunit;

namespace SGS.Modules.ORG.Tests;

/// <summary>ME 實驗室報表控制器的相依服務必須可由 DI 解析（先前缺少註冊，動作一呼叫就因無法啟用控制器而失敗）。</summary>
public class MeReportServicesTests
{
    private static ServiceProvider Build() =>
        new ServiceCollection()
            .AddLogging()
            .AddScoped<ILaboratoryQueryService, LaboratoryQueryService>()
            .AddMeLaboratoryReportServices()
            .BuildServiceProvider(validateScopes: true);

    [Fact]
    public void Controller_Dependencies_Resolve()
    {
        using var scope = Build().CreateScope();

        scope.ServiceProvider.GetRequiredService<IReportAuthorizationService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IReportCacheService>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<ILaboratoryQueryService>().Should().NotBeNull();
    }

    [Fact]
    public async Task Report_Authorization_Requires_Authenticated_User_Only()
    {
        using var scope = Build().CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IReportAuthorizationService>();

        (await auth.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "u")], "test")), "RPT_LAB_LIST")).Should().BeTrue();
        (await auth.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity()), "RPT_LAB_LIST")).Should().BeFalse();
    }

    [Fact]
    public async Task Prepare_Cache_RoundTrip_Keeps_Filtered_Sample_Data()
    {
        using var scope = Build().CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<ILaboratoryQueryService>();
        var cache = scope.ServiceProvider.GetRequiredService<IReportCacheService>();

        var data = await query.GetReportDataAsync("tester", "lab", new LaboratoryQueryRequest { Category = "ME", Status = "Active" });
        var key = await cache.PrepareAndCacheReportAsync(data);
        var restored = await cache.GetCacheAsync<LaboratoryListReportDto>(key);

        restored.Should().NotBeNull();
        restored!.Details.Should().OnlyContain(d => d.Category == "ME" && d.Status == "Active");
        restored.Details.Count().Should().Be(data.Details.Count());
    }
}
