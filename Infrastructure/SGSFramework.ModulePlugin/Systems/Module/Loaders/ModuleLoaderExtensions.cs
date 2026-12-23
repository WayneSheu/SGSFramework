using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.Controller;
using SGSFramework.Core.Abstractions.Entities.Modules;
using SGSFramework.Core.Abstractions.Logings;
using SGSFramework.Core.Configurations;
using SGSFramework.Core.Controllers.Services;
using SGSFramework.Core.Migrations;
using SGSFramework.Core.Security.Services;
using SGSFramework.ModulePlugin.Abstractions;
using SGSFramework.ModulePlugin.Configurations;
using SGSFramework.ModulePlugin.Systems.Controller.Repositories;
using SGSFramework.ModulePlugin.Systems.Module.Containers;
using SGSFramework.ModulePlugin.Systems.Module.Contexts;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.Loader;

// 刻意保留對已廢棄 [Menu] 屬性的相容讀取（舊模組尚未遷移至 [ControllerTitle]/[Function]），故於本檔抑制 CS0618。
#pragma warning disable CS0618

namespace SGSFramework.ModulePlugin.Systems.Module.Loaders;

public static class ModuleLoaderExtensions
{
    public static readonly ConcurrentDictionary<string, IModuleInitializer> InitializerRegistry = new();
    private static readonly ConcurrentDictionary<string, (ModuleAssemblyLoadContext Context, Assembly Assembly, IModuleInitializer Initializer)> LoadedModulesRegistry = new();
    private static ApplicationPartManager? _globalPartManager;

    static ModuleLoaderExtensions()
    {
        AssemblyLoadContext.Default.Resolving += (sender, assemblyName) =>
        {
            foreach (var registry in LoadedModulesRegistry.Values)
            {
                if (registry.Assembly.GetName().Name == assemblyName.Name)
                {
                    return registry.Assembly;
                }
            }
            return null;
        };
    }

    #region Service Collection & Middleware Extensions

    public static IServiceCollection AddModularModules(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        try
        {
            var partManager = services.GetApplicationPartManager();

            // 建置期即驗證 ModularSettings (TrustedThumbprint 必填)，並同步註冊為 IOptions<ModularOptions> 供執行期注入
            var modularOptions = configuration.GetValidatedOptions<ModularOptions>(ModularOptions.SectionName);
            services.AddValidatedOptions<ModularOptions>(ModularOptions.SectionName);
            string trustedThumbprint = modularOptions.TrustedThumbprint;

            services.AddSingleton(sp => new AssemblySecurityVerifier(
                sp.GetRequiredService<ILogger<AssemblySecurityVerifier>>(),
                trustedThumbprint));

            string absolutePluginPath = GetPluginsDirectory(modularOptions.PluginsPath);
            Log.Information(">>> [IIS/Host Path Fix] 開始掃描外掛目錄 (絕對路徑解析): {Path}", absolutePluginPath);

            if (!Directory.Exists(absolutePluginPath))
            {
                Log.Warning(">>> 外掛模組路徑不存在，系統將自動建立: {Path}", absolutePluginPath);
                Directory.CreateDirectory(absolutePluginPath);
            }

            var mainModuleFiles = Directory.GetFiles(absolutePluginPath, "*.dll")
                .Where(f => !Path.GetFileName(f).EndsWith(".Application.dll", StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).EndsWith(".Infrastructure.dll", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            Log.Information(">>> 找到 {Count} 個主模組入口 DLL 檔案", mainModuleFiles.Length);

            using var loggerFactory = LoggerFactory.Create(builder => builder.AddSerilog());
            var bootstrapVerifier = new AssemblySecurityVerifier(loggerFactory.CreateLogger<AssemblySecurityVerifier>(), trustedThumbprint);

            foreach (var mainDllPath in mainModuleFiles)
            {
                ModuleAssemblyLoadContext? currentContext = null;

                try
                {
                    if (!bootstrapVerifier.VerifyAssembly(mainDllPath))
                    {
                        Log.Warning(">>> [Security] 主模組數位簽章驗證失敗，已阻擋非法檔案載入. 檔案: {File}", mainDllPath);
                        QuarantineOrDeleteFile(mainDllPath);
                        continue;
                    }

                    currentContext = new ModuleAssemblyLoadContext(mainDllPath);

                    string directory = Path.GetDirectoryName(mainDllPath)!;
                    string baseModuleName = Path.GetFileNameWithoutExtension(mainDllPath);

                    string[] sidecarSuffixes = { ".Application.dll", ".Infrastructure.dll" };
                    foreach (var suffix in sidecarSuffixes)
                    {
                        string sidecarPath = Path.Combine(directory, baseModuleName + suffix);
                        if (File.Exists(sidecarPath))
                        {
                            if (!bootstrapVerifier.VerifyAssembly(sidecarPath))
                            {
                                Log.Warning(">>> [Security] 附屬組件數位簽章驗證失敗，已隔離: {File}", sidecarPath);
                                QuarantineOrDeleteFile(sidecarPath);
                                continue;
                            }

                            byte[] sidecarBytes = File.ReadAllBytes(sidecarPath);
                            string sidecarPdbPath = Path.ChangeExtension(sidecarPath, ".pdb");
                            byte[]? sidecarPdbBytes = File.Exists(sidecarPdbPath) ? File.ReadAllBytes(sidecarPdbPath) : null;

                            using var sidecarAsmStream = new MemoryStream(sidecarBytes);
                            using var sidecarPdbStream = sidecarPdbBytes != null ? new MemoryStream(sidecarPdbBytes) : null;

                            var sidecarAssembly = currentContext.LoadFromStream(sidecarAsmStream, sidecarPdbStream);

                            if (ContainsControllers(sidecarAssembly) && AddOrReplaceAssemblyPart(partManager, sidecarAssembly))
                            {
                                Log.Information(">>> [MVC 註冊] 成功將附屬 Controllers 組件加入 ApplicationParts: {AssemblyName}", sidecarAssembly.FullName);
                            }
                            Log.Information(">>> [模組上下文] 成功將依賴層組件載入至相同 ALC: {Path}", sidecarPath);
                        }
                    }

                    byte[] assemblyBytes = File.ReadAllBytes(mainDllPath);
                    string pdbPath = Path.ChangeExtension(mainDllPath, ".pdb");
                    byte[]? pdbBytes = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;

                    using var asmStream = new MemoryStream(assemblyBytes);
                    using var pdbStream = pdbBytes != null ? new MemoryStream(pdbBytes) : null;

                    var assembly = currentContext.LoadFromStream(asmStream, pdbStream);

                    // 同名組件只保留外掛 ALC 版本（取代而非並存），避免 AmbiguousMatchException 與跨 ALC 型別不一致
                    if (ContainsControllers(assembly) && AddOrReplaceAssemblyPart(partManager, assembly))
                    {
                        Log.Information(">>> [MVC 註冊] 成功將外掛 Controllers 組件加入 ApplicationParts: {AssemblyName}", assembly.FullName);
                    }

                    var types = assembly.GetTypes();
                    var initializerType = types.FirstOrDefault(t => typeof(IModuleInitializer).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);
                    if (initializerType != null)
                    {
                        Log.Information(">>> 成功找到模組初始化器: {Type}", initializerType.FullName);
                        var initializer = (IModuleInitializer)Activator.CreateInstance(initializerType)!;
                        initializer.RegisterDependencies(services, configuration);

                        InitializerRegistry[initializer.ModuleName] = initializer;
                        LoadedModulesRegistry[initializer.ModuleName] = (currentContext, assembly, initializer);

                        var container = new ModuleAssemblyContainer(assembly, currentContext, initializer.ModuleName);
                        services.AddSingleton(container);

                        string fullDllPath = Path.GetFullPath(mainDllPath);
                        services.AddHostedService(sp => new ModuleDatabaseInitializerHostedService(sp, assembly, initializer.ModuleName, fullDllPath, isHostBuiltin: false));

                        Log.Information("模組 {ModuleName} 依賴註冊設定完成。實體路徑: {Path}", initializer.ModuleName, fullDllPath);
                    }

                    services.AddSingleton(currentContext);
                    ClearUninstallMarker(directory, baseModuleName);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "載入模組失敗: {Dll}", mainDllPath);
                    if (currentContext != null)
                    {
                        try
                        {
                            currentContext.Unload();
                        }
                        catch (Exception ex2)
                        {
                            Log.Warning(ex2, ">>> [ModuleLoader] 卸載載入器內容時發生預期外的例外狀況，已略過。");
                        }
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "初始化模組載入路徑時發生未預期的系統錯誤。");
            throw;
        }

        PruneUnloadedModuleParts(services.GetApplicationPartManager());
        return services;
    }

    /// <summary>
    /// 移除「Host 專案直接參考、因而被 MVC 預設掃描加入」但實際未從 plugins 目錄載入的外掛模組組件。
    /// 否則其 Controller 會出現在 Scalar / OpenAPI 與路由中（卻沒有執行 DI 註冊、Migration 與功能目錄），
    /// 造成「plugins 只放 ORG，文件卻顯示全部模組」。已由外掛 ALC 載入者（含取代後的版本）一律保留。
    /// </summary>
    private static void PruneUnloadedModuleParts(ApplicationPartManager partManager)
    {
        var loaded = LoadedModulesRegistry.Values
            .Select(v => v.Assembly)
            .ToList();

        var stale = partManager.ApplicationParts
            .OfType<AssemblyPart>()
            .Where(p =>
            {
                string? name = p.Assembly.GetName().Name;
                return name is not null
                    && name.StartsWith("SGS.Modules.", StringComparison.OrdinalIgnoreCase)
                    && !loaded.Any(a => ReferenceEquals(a, p.Assembly))
                    && AssemblyLoadContext.GetLoadContext(p.Assembly) is { } ctx
                    && ctx == AssemblyLoadContext.Default;
            })
            .ToList();

        foreach (var part in stale)
        {
            partManager.ApplicationParts.Remove(part);
            Log.Information(">>> [MVC 註冊] 模組 {AssemblyName} 未存在於 plugins 目錄，已自 ApplicationParts 移除（不產生路由與 API 文件）。",
                part.Assembly.GetName().Name);
        }
    }

    public static async Task UseModularModulesAsync(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _globalPartManager = app.ApplicationServices.GetRequiredService<ApplicationPartManager>();

        foreach (var entry in LoadedModulesRegistry.Values)
        {
            var initializer = entry.Initializer;
            await Task.Run(async () =>
            {
                await initializer.OnApplicationConfigureAsync(app);
            });
        }
    }

    public static void UnloadModule(string moduleName)
    {
        ArgumentException.ThrowIfNullOrEmpty(moduleName);

        if (LoadedModulesRegistry.TryRemove(moduleName, out var tuple))
        {
            try
            {
                if (_globalPartManager is not null)
                {
                    var part = _globalPartManager.ApplicationParts
                        .FirstOrDefault(p => p.Name == tuple.Assembly.GetName().Name);

                    if (part is not null)
                    {
                        _globalPartManager.ApplicationParts.Remove(part);
                    }
                }

                tuple.Context.Unload();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            catch (Exception ex)
            {
                throw new MigrationException($"動態卸載模組 '{moduleName}' 時發生錯誤。", moduleName, "UnloadModule", ex);
            }
        }
    }

    public static IEnumerable<string> GetLoadedModuleNames()
    {
        return LoadedModulesRegistry.Keys.ToList();
    }

    public static IEnumerable<IModuleInitializer> GetAllInitializers()
    {
        return InitializerRegistry.Values;
    }

    #endregion

    #region Database Registration Methods (Single & Multiple Assemblies)

    /// <summary>
    /// 註冊單一模組與 Controller Metadata 至資料庫。
    /// </summary>
    public static async Task RegisterModuleToDbAsync(
        Assembly assembly,
        string moduleName,
        IServiceProvider serviceProvider,
        bool isHostBuiltin = true)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrEmpty(moduleName);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        string dllPath = assembly.Location;
        await RegisterModuleToDbAsync(new[] { assembly }, moduleName, dllPath, serviceProvider, isHostBuiltin);
    }

    /// <summary>
    /// 註冊單一 Assembly 模組與 Controller Metadata 至資料庫（指定 DLL 路徑）。
    /// </summary>
    public static async Task RegisterModuleToDbAsync(
        Assembly assembly,
        string moduleName,
        string dllPath,
        IServiceProvider serviceProvider,
        bool isHostBuiltin = false)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        await RegisterModuleToDbAsync(new[] { assembly }, moduleName, dllPath, serviceProvider, isHostBuiltin);
    }

    /// <summary>
    /// 註冊多個 Assemblies (系統核心模組) 與 Controller Metadata 至資料庫。
    /// </summary>
    public static async Task RegisterModuleToDbAsync(
        IEnumerable<Assembly> assemblies,
        string moduleName,
        string dllPath,
        IServiceProvider serviceProvider,
        bool isHostBuiltin = false)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        ArgumentException.ThrowIfNullOrEmpty(moduleName);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        // 模組（重新）註冊即視為已部署：解除「模組管理 > 卸載」的記憶體標記
        SGSFramework.Core.Abstractions.Entities.Controller.FunctionStatusRules.UnmarkModuleRemoved(moduleName);

        var assemblyList = assemblies.Where(a => a != null).ToList();
        if (assemblyList.Count == 0)
        {
            Log.Warning(">>> [RegisterModuleToDbAsync] 傳入的 Assembly 列表為空，忽略註冊作業。模組名稱: {ModuleName}", moduleName);
            return;
        }

        using var scope = serviceProvider.CreateScope();
        var scopedSp = scope.ServiceProvider;

        var moduleRepo = scopedSp.GetRequiredService<IModuleRepository>();
        var controllerRepo = scopedSp.GetRequiredService<IDynamicControllerRepository<ControllerMetadata>>();
        var configuration = scopedSp.GetRequiredService<IConfiguration>();

        string checksum = string.Empty;
        string targetPath = dllPath;

        if (!string.IsNullOrEmpty(targetPath) && File.Exists(targetPath))
        {
            try
            {
                using var stream = File.OpenRead(targetPath);
                using var sha256 = System.Security.Cryptography.SHA256.Create();
                byte[] hashBytes = sha256.ComputeHash(stream);
                checksum = Convert.ToHexString(hashBytes).ToLowerInvariant();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, ">>> [Checksum] 無法讀取檔案計算 Hash: {Path}", targetPath);
            }
        }

        // 1. 解析 ModuleTitle: [ModuleAttribute] -> [AssemblyTitleAttribute] -> moduleName
        var primaryAssembly = assemblyList.First();
        var moduleAttr = primaryAssembly.GetCustomAttribute<ModuleAttribute>();
        var assemblyTitleAttr = primaryAssembly.GetCustomAttribute<AssemblyTitleAttribute>();

        string moduleTitle = !string.IsNullOrWhiteSpace(moduleAttr?.Title)
            ? moduleAttr.Title
            : (!string.IsNullOrWhiteSpace(assemblyTitleAttr?.Title) ? assemblyTitleAttr.Title : moduleName);

        // 保留管理者於「模組管理」停用的決策：既有模組沿用資料庫狀態，新模組預設啟用；核心模組一律啟用
        var existingModule = await moduleRepo.GetModuleByNameAsync(moduleName);
        bool isActive = existingModule is null
            || existingModule.IsActive
            || FunctionStatusRules.IsProtectedModule(moduleName);

        if (!isActive)
        {
            Log.Information(">>> 模組 [{ModuleName}] 已由管理者停用，維持停用狀態 (其 API 與選單將被攔截)。", moduleName);
        }

        // 外掛以記憶體串流載入時 Assembly.Location 為空：無法取得實體路徑 / 計算 Hash 時，
        // 沿用資料庫既有值，避免啟動流程把部署時寫入的 Checksum 與路徑覆寫為空字串
        if (string.IsNullOrEmpty(checksum) && existingModule is not null && !string.IsNullOrEmpty(existingModule.Checksum))
        {
            checksum = existingModule.Checksum;
        }

        string assemblyPath = string.IsNullOrEmpty(targetPath) ? primaryAssembly.Location : targetPath;
        if (string.IsNullOrEmpty(assemblyPath) && existingModule is not null)
        {
            assemblyPath = existingModule.AssemblyPath ?? string.Empty;
        }

        // 寫入/更新當前模組的中繼資料 (包含 ModuleTitle)
        var moduleMeta = new ModuleMetadata
        {
            ModuleName = moduleName,
            ModuleTitle = moduleTitle,
            Version = primaryAssembly.GetName().Version?.ToString() ?? "1.0.0",
            AssemblyPath = assemblyPath,
            IsActive = isActive,
            LastLoadedAt = DateTime.UtcNow,
            Checksum = checksum,
            Domain = string.IsNullOrWhiteSpace(moduleAttr?.Domain) ? null : moduleAttr.Domain.Trim(),
            Description = string.IsNullOrWhiteSpace(moduleAttr?.Description) ? null : moduleAttr.Description.Trim()
        };
        await moduleRepo.UpsertAsync(moduleMeta);

        // 2. 僅從傳入的 Assemblies 中精準收集 Controller
        var controllerTypes = new List<Type>();
        foreach (var asm in assemblyList)
        {
            controllerTypes.AddRange(GetControllerTypesFromAssembly(asm));
        }

        controllerTypes = controllerTypes.Distinct().ToList();

        Log.Information(">>> [Controller Scan] 於模組 '{ModuleName}' ({AsmCount} 個 Assembly) 掃描到 {Count} 個原生 Controller 類別。",
            moduleName, assemblyList.Count, controllerTypes.Count);

        var newMetas = ExtractControllerMetadatas(controllerTypes, moduleName, moduleTitle);

        // 3. 寫入/更新 ControllerMetadata
        await controllerRepo.RegisterAsync(moduleName, newMetas);
        Log.Information(">>> [DynamicController] 同步完成：模組 '{Module}' 已寫入 {Count} 筆 ControllerMetadata 至資料庫。", moduleName, newMetas.Count);
    }

    #endregion

    #region Private Helper Methods

    /// <summary>
    /// 將外掛組件加入 ApplicationParts；若已存在同名但來自其他載入內容（例如 Host 專案直接參考而由 Default Context 載入）的組件，
    /// 以外掛 ALC 的組件取代。否則 MVC 會使用 Host 版 Controller，其 MediatR Request / DbContext 型別與外掛 ALC 中
    /// 註冊至 DI 的型別不同，導致 "No service for type IRequestHandler&lt;...&gt;"。
    /// </summary>
    /// <returns>是否有新增或取代</returns>
    private static bool AddOrReplaceAssemblyPart(ApplicationPartManager partManager, Assembly assembly)
    {
        string? asmName = assembly.GetName().Name;
        if (string.IsNullOrEmpty(asmName)) return false;

        var sameName = partManager.ApplicationParts
            .OfType<AssemblyPart>()
            .Where(p => string.Equals(p.Assembly.GetName().Name, asmName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (sameName.Any(p => ReferenceEquals(p.Assembly, assembly))) return false;

        foreach (var duplicate in sameName)
        {
            partManager.ApplicationParts.Remove(duplicate);
            Log.Warning(">>> [MVC 註冊] 移除來自其他載入內容的同名組件 {AssemblyName}（{Context}），改用外掛 ALC 版本以避免型別不一致。",
                asmName, AssemblyLoadContext.GetLoadContext(duplicate.Assembly)?.Name ?? "Default");
        }

        partManager.ApplicationParts.Add(new AssemblyPart(assembly));
        return true;
    }

    private static bool HasAssemblyPart(ApplicationPartManager partManager, Assembly assembly)
    {
        string? asmName = assembly.GetName().Name;
        if (string.IsNullOrEmpty(asmName)) return false;

        return partManager.ApplicationParts
            .OfType<AssemblyPart>()
            .Any(p => string.Equals(p.Assembly.GetName().Name, asmName, StringComparison.OrdinalIgnoreCase));
    }

    private static ApplicationPartManager GetApplicationPartManager(this IServiceCollection services)
    {
        var sd = services.FirstOrDefault(s => s.ServiceType == typeof(ApplicationPartManager));
        if (sd?.ImplementationInstance is ApplicationPartManager managerInstance)
        {
            return managerInstance;
        }

        var partManager = new ApplicationPartManager();
        services.AddSingleton(partManager);
        return partManager;
    }

    private static bool ContainsControllers(Assembly assembly)
    {
        try
        {
            return Array.Exists(assembly.GetTypes(), type =>
                type.IsPublic &&
                !type.IsAbstract &&
                type.IsClass &&
                (type.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) ||
                 type.IsDefined(typeof(ApiControllerAttribute), inherit: true) ||
                 typeof(ControllerBase).IsAssignableFrom(type)));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>模組已重新部署並載入：清除「已卸載」標記，讓後續建置恢復更新此模組</summary>
    private static void ClearUninstallMarker(string pluginsDirectory, string assemblyName)
    {
        try
        {
            ModuleUninstallMarker.Clear(pluginsDirectory, assemblyName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, ">>> 無法清除模組 {Module} 的已卸載標記", assemblyName);
        }
    }

    private static string GetPluginsDirectory(string? configPath)
    {
        string relativeOrAbsolutePath = string.IsNullOrWhiteSpace(configPath) ? "plugins" : configPath;

        return Path.IsPathRooted(relativeOrAbsolutePath)
            ? relativeOrAbsolutePath
            : Path.Combine(AppContext.BaseDirectory, relativeOrAbsolutePath);
    }

    private static List<Type> GetControllerTypesFromAssembly(Assembly asm)
    {
        try
        {
            return asm.GetTypes()
                .Where(t => !t.IsAbstract && t.IsClass && t.IsPublic &&
                           (t.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) ||
                            t.IsDefined(typeof(ApiControllerAttribute), inherit: true) ||
                            typeof(ControllerBase).IsAssignableFrom(t)))
                .ToList();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types
                .Where(t => t != null && !t.IsAbstract && t.IsClass && t.IsPublic &&
                            (t.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) ||
                             t.IsDefined(typeof(ApiControllerAttribute), inherit: true) ||
                             typeof(ControllerBase).IsAssignableFrom(t)))
                .Select(t => t!)
                .ToList();
        }
    }

    private static List<ControllerMetadata> ExtractControllerMetadatas(List<Type> controllerTypes, string moduleName, string moduleTitle)
    {
        var newMetas = new List<ControllerMetadata>();

        foreach (var ctrlType in controllerTypes)
        {
            var routeAttrs = ctrlType.GetCustomAttributes<RouteAttribute>(inherit: true).ToList();
            string cleanControllerName = ctrlType.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase)
                ? ctrlType.Name[..^10]
                : ctrlType.Name;

            string baseRoute = routeAttrs.FirstOrDefault()?.Template ?? $"api/{cleanControllerName}";

            var ctrlTitleAttr = ctrlType.GetCustomAttribute<ControllerTitleAttribute>();
            var ctrlPermAttr = ctrlType.GetCustomAttribute<RequiresPermissionAttribute>();
            var descAttr = ctrlType.GetCustomAttribute<DescriptionAttribute>();
            var orderAttr = ctrlType.GetCustomAttribute<OrderAttribute>();

            string controllerTitle = !string.IsNullOrWhiteSpace(ctrlTitleAttr?.Title)
                ? ctrlTitleAttr.Title
                : cleanControllerName;

            var actions = ctrlType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                .Where(m => m.IsPublic &&
                           !m.IsSpecialName &&
                           !m.IsDefined(typeof(NonActionAttribute), inherit: true) &&
                           m.DeclaringType != typeof(object) &&
                           m.DeclaringType != typeof(ControllerBase) &&
                           m.DeclaringType != typeof(Microsoft.AspNetCore.Mvc.Controller));

            foreach (var action in actions)
            {
                string actionName = action.Name;
                string routeTemplate = baseRoute;

                var httpGet = action.GetCustomAttribute<HttpGetAttribute>();
                var httpPost = action.GetCustomAttribute<HttpPostAttribute>();
                var httpPut = action.GetCustomAttribute<HttpPutAttribute>();
                var httpDelete = action.GetCustomAttribute<HttpDeleteAttribute>();
                var httpPatch = action.GetCustomAttribute<HttpPatchAttribute>();

                string? actionSubRoute = httpGet?.Template ?? httpPost?.Template ?? httpPut?.Template ?? httpDelete?.Template ?? httpPatch?.Template;

                if (!string.IsNullOrEmpty(actionSubRoute))
                {
                    routeTemplate = actionSubRoute.StartsWith('/') || actionSubRoute.StartsWith("~/")
                        ? actionSubRoute
                        : $"{baseRoute}/{actionSubRoute}";
                }

                var actionFuncAttr = action.GetCustomAttribute<FunctionAttribute>();
                var actionMenu = action.GetCustomAttribute<MenuAttribute>();
                var actionPerm = action.GetCustomAttribute<RequiresPermissionAttribute>() ?? ctrlPermAttr;
                var actionDesc = action.GetCustomAttribute<DescriptionAttribute>() ?? descAttr;
                var actionOrder = action.GetCustomAttribute<OrderAttribute>() ?? orderAttr;

                string displayName = !string.IsNullOrWhiteSpace(actionFuncAttr?.Title)
                    ? actionFuncAttr.Title
                    : (actionMenu?.Name ?? actionName);

                string icon = actionFuncAttr?.Icon ?? actionMenu?.Icon ?? ctrlTitleAttr?.Icon ?? string.Empty;
                int displayOrder = actionFuncAttr?.Order ?? actionOrder?.Order ?? ctrlTitleAttr?.Order ?? 0;
                string? description = actionFuncAttr?.Description ?? actionDesc?.Description ?? ctrlTitleAttr?.Description;

                newMetas.Add(new ControllerMetadata
                {
                    Id = Guid.NewGuid(),
                    ModuleName = moduleName,
                    ModuleTitle = moduleTitle,
                    ControllerName = ctrlType.Name,
                    ControllerTitle = controllerTitle,
                    ActionName = actionName,
                    DisplayName = displayName,
                    RouteTemplate = routeTemplate,
                    ParentMenuName = controllerTitle,
                    Icon = icon,
                    DisplayOrder = displayOrder,
                    PermissionKey = actionPerm?.PermissionKey ?? string.Empty,
                    Description = description,
                    ControllerTypeName = ctrlType.FullName ?? ctrlType.Name,
                    Version = ctrlType.Assembly.GetName().Version?.ToString() ?? "1.0.0.0",
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        return newMetas;
    }

    private static void QuarantineOrDeleteFile(string dllPath)
    {
        try
        {
            var fileInfo = new FileInfo(dllPath);
            if (!fileInfo.Exists) return;

            string quarantineDir = Path.Combine(fileInfo.DirectoryName!, "quarantine");
            Directory.CreateDirectory(quarantineDir);

            string timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");

            string mainDest = Path.Combine(quarantineDir, $"{timestamp}_{fileInfo.Name}");
            if (File.Exists(mainDest)) File.Delete(mainDest);
            File.Move(dllPath, mainDest);

            string baseName = Path.GetFileNameWithoutExtension(dllPath);
            if (baseName.EndsWith(".Application", StringComparison.OrdinalIgnoreCase) ||
                baseName.EndsWith(".Infrastructure", StringComparison.OrdinalIgnoreCase))
            {
                baseName = baseName[..^12];
            }

            var relatedExtensions = new[] { ".dll", ".pdb" };
            var candidateSuffixes = new[] { "", ".Application", ".Infrastructure" };

            foreach (var suffix in candidateSuffixes)
            {
                foreach (var ext in relatedExtensions)
                {
                    string relatedFileName = $"{baseName}{suffix}{ext}";
                    string relatedPath = Path.Combine(fileInfo.DirectoryName!, relatedFileName);

                    if (File.Exists(relatedPath) && !Path.GetFullPath(relatedPath).Equals(Path.GetFullPath(dllPath), StringComparison.OrdinalIgnoreCase))
                    {
                        string relatedDest = Path.Combine(quarantineDir, $"{timestamp}_{relatedFileName}");
                        if (File.Exists(relatedDest)) File.Delete(relatedDest);
                        File.Move(relatedPath, relatedDest);
                    }
                }
            }

            Log.Warning(">>> [Security Incident] 非法或未授權簽章模組及其相關檔案已被強制隔離至: {Path}", quarantineDir);
        }
        catch (IOException ioEx)
        {
            Log.Error(">>> [Security Error] 隔離檔案無法移動，嘗試刪除失敗: {Path}, 錯誤: {Msg}", dllPath, ioEx.Message);
        }
        catch (Exception ex)
        {
            Log.Fatal(">>> [Security Critical] 隔離程序發生嚴重異常: {Msg}", ex.Message);
        }
    }

    #endregion
}