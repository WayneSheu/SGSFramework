using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.AuthTokenBucket.Configurations;
using SGSFramework.Core.Abstractions.Entities.Controller;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SGSFramework.ModulePlugin.Systems.Module.Loaders;

/// <summary>
/// 模組上傳並註冊中繼資料後的收尾：判斷是否須重新啟動才能使用，並立即同步選單。
/// 選單種子平時只在啟動時執行，未在此同步時，功能與權限清單已有新模組，選單管理卻要到重新啟動後才出現。
/// </summary>
public static class ModuleDeploymentFinalizer
{
    /// <returns>模組是否須重新啟動 API 才能使用</returns>
    public static async Task<bool> CompleteAsync(IServiceProvider services, string moduleName, ILogger logger, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleName);
        ArgumentNullException.ThrowIfNull(logger);

        // 執行中的 MVC 尚無此模組的 Controller：頁面與 API 都還不能用，導覽選單先不顯示，避免點入後 404
        var actions = services.GetService<IActionDescriptorCollectionProvider>();
        bool pending = actions is not null && !actions.ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .Any(a => string.Equals(a.ControllerTypeInfo.Assembly.GetName().Name, moduleName, StringComparison.OrdinalIgnoreCase));
        FunctionStatusRules.SetModulePendingRestart(moduleName, pending);

        using var scope = services.CreateScope();
        if (scope.ServiceProvider.GetService<IOptions<SeedMenuOptions>>()?.Value.Enabled == false)
        {
            logger.LogInformation("SeedMenu:Enabled = false，模組 [{ModuleName}] 部署後不自動同步選單。", moduleName);
            return pending;
        }

        try
        {
            if (scope.ServiceProvider.GetService<IMenuSeedService>() is { } menus)
            {
                await menus.SeedAndSyncMenusAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 模組檔案與中繼資料已就緒，選單同步失敗不視為部署失敗；重新啟動或手動同步即可補上
            logger.LogError(ex, "模組 [{ModuleName}] 部署後同步選單失敗，請於選單管理手動同步。", moduleName);
        }

        return pending;
    }
}
