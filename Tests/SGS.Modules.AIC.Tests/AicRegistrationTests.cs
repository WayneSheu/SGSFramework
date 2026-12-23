using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.AIC.Application.Services;
using SGS.Modules.AIC.Initializer;
using SGSFramework.Core.Ai;
using Xunit;

namespace SGS.Modules.AIC.Tests;

public class AicRegistrationTests
{
    private static IServiceCollection CoreServices(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddLogging();
        return services.AddSGSFrameworkAi();
    }

    [Fact]
    public void 未安裝模組_使用Core基本版()
    {
        using var sp = CoreServices(new ConfigurationBuilder().Build()).BuildServiceProvider();
        sp.GetRequiredService<IAiTaskScheduler>().Should().BeOfType<BasicAiTaskScheduler>();
    }

    [Fact]
    public void 安裝模組_取代為完整版且全行程唯一()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = CoreServices(configuration);
        new ModuleAicInitializer().RegisterDependencies(services, configuration);

        using var sp = services.BuildServiceProvider();
        var scheduler = sp.GetServices<IAiTaskScheduler>().Should().ContainSingle().Subject;
        scheduler.Should().BeOfType<AiTaskScheduler>();
        sp.GetRequiredService<IAiTaskScheduler>().Should().BeSameAs(scheduler);
    }
}
