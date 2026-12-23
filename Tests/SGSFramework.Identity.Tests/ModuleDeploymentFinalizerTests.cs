using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Configurations;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.ModulePlugin.Systems.Module.Loaders;
using System.Reflection;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>手動部署模組後，選單須立即同步；尚未掛載 Controller 的模組不可出現在導覽選單</summary>
public sealed class ModuleDeploymentFinalizerTests
{
    private readonly IMenuSeedService _menus = Substitute.For<IMenuSeedService>();

    private ServiceProvider Services(bool seedEnabled = true)
    {
        var actions = Substitute.For<IActionDescriptorCollectionProvider>();
        actions.ActionDescriptors.Returns(new ActionDescriptorCollection(
            [new ControllerActionDescriptor { ControllerTypeInfo = typeof(ModuleDeploymentFinalizerTests).GetTypeInfo() }], 1));
        return new ServiceCollection()
            .AddSingleton(actions)
            .AddSingleton(_menus)
            .Configure<SeedMenuOptions>(o => o.Enabled = seedEnabled)
            .BuildServiceProvider();
    }

    [Fact]
    public async Task 新模組_立即同步選單_並於重啟前自導覽選單隱藏()
    {
        var module = $"SGS.Modules.Test{Guid.NewGuid():N}";
        await using var services = Services();
        try
        {
            (await ModuleDeploymentFinalizer.CompleteAsync(services, module, NullLogger.Instance)).Should().BeTrue();

            await _menus.Received(1).SeedAndSyncMenusAsync(Arg.Any<CancellationToken>());
            FunctionStatusRules.GetUnavailableModuleNames().Should().Contain(module);
            FunctionStatusRules.GetRemovedModuleNames().Should().NotContain(module, "維護畫面仍須列出");
        }
        finally
        {
            FunctionStatusRules.SetModulePendingRestart(module, false);
        }
    }

    [Fact]
    public async Task 已掛載的模組重新上傳_不需隱藏選單()
    {
        var module = typeof(ModuleDeploymentFinalizerTests).Assembly.GetName().Name!;
        await using var services = Services();

        (await ModuleDeploymentFinalizer.CompleteAsync(services, module, NullLogger.Instance)).Should().BeFalse();
        FunctionStatusRules.GetUnavailableModuleNames().Should().NotContain(module);
    }

    [Fact]
    public async Task 關閉SeedMenu時不同步_同步失敗時不影響部署()
    {
        var module = $"SGS.Modules.Test{Guid.NewGuid():N}";
        try
        {
            await using (var disabled = Services(seedEnabled: false))
            {
                await ModuleDeploymentFinalizer.CompleteAsync(disabled, module, NullLogger.Instance);
            }
            await _menus.DidNotReceive().SeedAndSyncMenusAsync(Arg.Any<CancellationToken>());

            _menus.SeedAndSyncMenusAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("db"));
            await using var services = Services();
            await FluentActions.Awaiting(() => ModuleDeploymentFinalizer.CompleteAsync(services, module, NullLogger.Instance)).Should().NotThrowAsync();
        }
        finally
        {
            FunctionStatusRules.SetModulePendingRestart(module, false);
        }
    }
}
