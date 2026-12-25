namespace SGSFramework.ApiInfrastructure.Filters;

using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SGSFramework.ApiInfrastructure.Extensions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// OpenAPI 全域文件轉換器，彙整 x-module-title 與 Controller Tags 建構 Scalar UI 之 x-tagGroups 樹狀結構。
/// </summary>
public sealed class DynamicControllerDocumentFilter : IOpenApiDocumentTransformer
{
    private const string DefaultModuleName = "通用模組";
    private const string DefaultControllerName = "一般功能";

    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            document.Tags ??= new HashSet<OpenApiTag>();

            if (document.Paths == null || document.Paths.Count == 0)
            {
                return Task.CompletedTask;
            }

            var moduleGroups = new Dictionary<string, ModuleGroup>(StringComparer.OrdinalIgnoreCase);

            foreach (var pathItem in document.Paths.Values)
            {
                if (pathItem?.Operations == null) continue;

                foreach (var operation in pathItem.Operations.Values)
                {
                    if (operation == null) continue;

                    // 取得第二層 Controller Title
                    var controllerTitle = operation.Tags?.FirstOrDefault()?.Name ?? DefaultControllerName;

                    if (!document.Tags.Any(t => string.Equals(t.Name, controllerTitle, StringComparison.Ordinal)))
                    {
                        document.Tags.Add(new OpenApiTag
                        {
                            Name = controllerTitle,
                            Description = $"{controllerTitle} 相關 API 接口"
                        });
                    }

                    // 取得第一層 Section Title
                    string moduleTitle = DefaultModuleName;
                    if (operation.Extensions != null &&
                        operation.Extensions.TryGetValue("x-module-title", out var ext) &&
                        ext is OpenApiJsonNodeExtension jsonExt)
                    {
                        var rawValue = jsonExt.Node?.ToString()?.Trim('"');
                        if (!string.IsNullOrWhiteSpace(rawValue))
                        {
                            moduleTitle = rawValue;
                        }
                    }

                    string domain = ReadString(operation, "x-module-domain") ?? DefaultDomain;
                    int domainOrder = ReadInt(operation, "x-module-domain-order", 99);
                    int moduleOrder = ReadInt(operation, "x-module-order", 0);

                    // 以「領域類別 + 模組」為鍵，避免不同領域同名模組互相合併
                    var key = $"{domain}{moduleTitle}";
                    if (!moduleGroups.TryGetValue(key, out var group))
                    {
                        group = new ModuleGroup(domain, domainOrder, moduleTitle, moduleOrder);
                        moduleGroups[key] = group;
                    }
                    group.Tags.Add(controllerTitle);
                }
            }

            BuildScalarTagGroups(document, moduleGroups);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("建構 API 階層結構文件時發生錯誤。", ex);
        }

        return Task.CompletedTask;
    }

    private const string DefaultDomain = "其他領域類";

    private sealed record ModuleGroup(string Domain, int DomainOrder, string Module, int ModuleOrder)
    {
        public HashSet<string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static string? ReadString(Microsoft.OpenApi.OpenApiOperation operation, string name)
    {
        if (operation.Extensions != null &&
            operation.Extensions.TryGetValue(name, out var ext) &&
            ext is OpenApiJsonNodeExtension json)
        {
            var v = json.Node?.ToString()?.Trim('"');
            return string.IsNullOrWhiteSpace(v) ? null : v;
        }
        return null;
    }

    private static int ReadInt(Microsoft.OpenApi.OpenApiOperation operation, string name, int fallback)
        => int.TryParse(ReadString(operation, name), out var n) ? n : fallback;

    /// <summary>
    /// Scalar 的 x-tagGroups 僅支援「群組 → 標籤」單層，無法原生表達三層。
    /// 因此將「領域類別 › 模組」合併為群組名稱（依 DomainOrder、模組 Order 排序，
    /// 同領域的模組在側欄相鄰且有相同前綴），群組底下為 Controller 標籤，其下為 API 端點。
    /// </summary>
    private static void BuildScalarTagGroups(OpenApiDocument document, Dictionary<string, ModuleGroup> moduleGroups)
    {
        if (moduleGroups.Count == 0) return;

        var tagGroupsArray = new JsonArray();

        foreach (var g in moduleGroups.Values
                     .OrderBy(x => x.DomainOrder)
                     .ThenBy(x => x.Domain, StringComparer.Ordinal)
                     .ThenBy(x => x.ModuleOrder)
                     .ThenBy(x => x.Module, StringComparer.Ordinal))
        {
            var tagList = new JsonArray();
            foreach (var tag in g.Tags)
            {
                tagList.Add(JsonValue.Create(tag));
            }

            tagGroupsArray.Add(new JsonObject
            {
                ["name"] = $"{g.Domain} › {g.Module}",
                ["tags"] = tagList
            });
        }

        document.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        document.Extensions["x-tagGroups"] = new OpenApiJsonNodeExtension(tagGroupsArray);
    }
}
