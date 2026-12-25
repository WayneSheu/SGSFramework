using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SGSFramework.AuthTokenBucket.Services;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.ModulePlugin.Abstractions;
using SGSFramework.ModulePlugin.Configurations;
using SGSFramework.ModulePlugin.Services;
using SGSFramework.ModulePlugin.Systems.Module.Loaders;
using Xunit;

namespace SGSFramework.Identity.Tests;

/// <summary>卸載模組後留下標記，讓建置不再把模組複製回 plugins</summary>
public sealed class ModuleUninstallMarkerTests
{
    private static readonly string Plugins = Path.Combine(AppContext.BaseDirectory, "plugins");

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // 檔案先前已被手動移除，仍須留下標記
    public async Task 卸載模組_移除組件並留下標記(bool dllExists)
    {
        var module = $"SGS.Modules.Test{Guid.NewGuid():N}";
        Directory.CreateDirectory(Plugins);
        var dll = Path.Combine(Plugins, module + ".dll");
        var marker = Path.Combine(Plugins, module + ModuleUninstallMarker.Extension);
        if (dllExists) await File.WriteAllTextAsync(dll, "stub");
        using var cache = new MemoryCache(new MemoryCacheOptions());

        try
        {
            await new ModuleManagementApplicationService(
                Substitute.For<IModuleRegistry>(), Substitute.For<IModuleRepository>(), Substitute.For<IServiceProvider>(),
                Substitute.For<IHostApplicationLifetime>(), Microsoft.Extensions.Options.Options.Create(new ModularOptions()), cache,
                Substitute.For<IPermissionChangeNotifier>(), NullLogger<ModuleManagementApplicationService>.Instance)
                .RemoveModuleAsync(module);

            File.Exists(dll).Should().BeFalse();
            File.Exists(marker).Should().BeTrue();

            ModuleUninstallMarker.Clear(Plugins, module);
            File.Exists(marker).Should().BeFalse("重新部署後須恢復建置複製");
        }
        finally
        {
            FunctionStatusRules.UnmarkModuleRemoved(module);
            File.Delete(dll);
            File.Delete(marker);
        }
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("sub/evil")]
    public void 組件名稱含目錄_拒絕寫入(string name) =>
        FluentActions.Invoking(() => ModuleUninstallMarker.Mark(Plugins, name)).Should().Throw<ArgumentException>();
}
