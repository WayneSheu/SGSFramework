using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.DFM.Application.Abstractions;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGSFramework.Core.Results;
using SGSFramework.DynamicForms.Engine;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>
/// 內建資料來源 dfm.lookup：讀取「選項清單」（LookupItems）。參數 list 指定清單代碼；
/// 級聯時以第一個父欄位值比對 ParentValue。
/// </summary>
public sealed class LookupDataSourceProvider(DFMDbContext db) : IFormDataSourceProvider
{
    public const string ProviderCode = "dfm.lookup";

    public string Code => ProviderCode;
    public string Name => "選項清單";
    public string? Description => "由「選項清單」維護的代碼表；可設定上層值做級聯下拉（例如縣市 → 行政區）。";
    public IReadOnlyList<string> ParameterNames { get; } = ["list"];
    public bool SupportsCascade => true;

    public async Task<IReadOnlyList<FieldOption>> GetOptionsAsync(DataSourceQuery query, CancellationToken cancellationToken)
    {
        if (!query.Parameters.TryGetValue("list", out var list) || string.IsNullOrWhiteSpace(list)) return [];

        var q = db.LookupItems.AsNoTracking().Where(x => x.ListCode == list && x.IsEnabled);
        if (query.ParentValues.Count > 0)
        {
            var parent = query.ParentValues[0];
            if (string.IsNullOrEmpty(parent)) return [];
            q = q.Where(x => x.ParentValue == parent);
        }
        else
        {
            q = q.Where(x => x.ParentValue == null);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
            q = q.Where(x => x.Label.Contains(query.Search) || x.Value.Contains(query.Search));

        return await q.OrderBy(x => x.SortOrder).ThenBy(x => x.Value)
            .Take(1000)
            .Select(x => new FieldOption { Value = x.Value, Label = x.Label })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// 資料來源與非同步函式登錄：列出可用代碼、取得選項，並在送出時驗證選項值與寫入 *_label 快照。
/// </summary>
public sealed class DataSourceService(IEnumerable<IFormDataSourceProvider> providers, IEnumerable<IAsyncFormFunction> functions)
{
    private readonly Dictionary<string, IFormDataSourceProvider> _providers =
        providers.GroupBy(p => p.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

    private readonly Dictionary<string, IAsyncFormFunction> _functions =
        functions.GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

    public IReadOnlySet<string> KnownDataSources => _providers.Keys.ToHashSet(StringComparer.Ordinal);
    public IReadOnlySet<string> KnownAsyncFunctions => _functions.Keys.ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<DataSourceInfoDto> ListDataSources() =>
        _providers.Values.OrderBy(p => p.Code, StringComparer.Ordinal)
            .Select(p => new DataSourceInfoDto(p.Code, p.Name, p.Description, p.ParameterNames, p.SupportsCascade))
            .ToList();

    public IReadOnlyList<AsyncFunctionInfoDto> ListAsyncFunctions() =>
        _functions.Values.OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => new AsyncFunctionInfoDto(f.Name, f.Description)).ToList();

    public async Task<Result<IReadOnlyList<FieldOption>>> GetOptionsAsync(string code, DataSourceOptionsRequest request, DfmActor actor, CancellationToken ct)
    {
        if (!_providers.TryGetValue(code, out var provider))
            return Result.Failure<IReadOnlyList<FieldOption>>(DfmErrors.Validation($"資料來源未登記：{code}", "DFM.DATASOURCE_UNKNOWN"));

        var query = new DataSourceQuery(
            request.Parameters ?? new Dictionary<string, string>(),
            request.ParentValues ?? [],
            string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(),
            actor);
        return Result.Success(await provider.GetOptionsAsync(query, ct).ConfigureAwait(false));
    }

    /// <summary>執行 Schema 規則用到的非同步函式；結果組成評估上下文的 async 物件。</summary>
    public async Task<JsonObject> RunAsyncFunctionsAsync(FormSchema schema, AsyncFormFunctionContext context, CancellationToken ct)
    {
        var result = new JsonObject();
        foreach (var name in schema.ValidationRules.SelectMany(r => r.AsyncFunctions).Distinct(StringComparer.Ordinal))
        {
            if (!_functions.TryGetValue(name, out var fn)) continue;
            result[name] = await fn.ExecuteAsync(context with { Data = (JsonObject)context.Data.DeepClone() }, ct).ConfigureAwait(false);
        }
        return result;
    }

    /// <summary>
    /// 驗證資料來源欄位的值確實存在於 provider 回傳的選項中，並寫入 *_label 快照。
    /// <paramref name="errors"/> 為 null 時只寫快照、不檢查（存草稿用）。
    /// </summary>
    public async Task ApplyDataSourceAsync(FormSchema schema, JsonObject data, FormState state, DfmActor actor,
        Dictionary<string, List<string>>? errors, CancellationToken ct)
    {
        var cache = new Dictionary<string, IReadOnlyList<FieldOption>>(StringComparer.Ordinal);

        foreach (var field in schema.AllFields())
        {
            if (field.Component == FieldComponent.Repeater && data[field.Key] is JsonArray rows)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] is not JsonObject row) continue;
                    foreach (var col in (field.Columns ?? []).Where(c => c.DataSource is not null))
                    {
                        var path = FormPaths.Cell(field.Key, i, col.Key);
                        if (!state[path].Visible) continue;
                        await ApplyFieldAsync(col, row, row, data, path, actor, errors, cache, ct).ConfigureAwait(false);
                    }
                }
            }
            else if (field.DataSource is not null && state[field.Key].Visible)
            {
                await ApplyFieldAsync(field, data, null, data, field.Key, actor, errors, cache, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ApplyFieldAsync(FormField field, JsonObject target, JsonObject? row, JsonObject form, string path, DfmActor actor,
        Dictionary<string, List<string>>? errors, Dictionary<string, IReadOnlyList<FieldOption>> cache, CancellationToken ct)
    {
        var labelKey = FormPaths.LabelKey(field.Key);
        var value = target[field.Key];
        if (JsonLogic.IsBlank(value)) { target.Remove(labelKey); return; }

        var ds = field.DataSource!;
        if (!_providers.TryGetValue(ds.Code, out var provider))
        {
            AddError(errors, path, $"{field.Label} 的資料來源已停用。");
            return;
        }

        // 父值：同列欄位優先，否則取頂層欄位
        var parents = ds.DependsOn.Select(dep =>
        {
            JsonNode? v = null;
            if (row is not null && row.TryGetPropertyValue(dep, out var rv)) v = rv;
            else form.TryGetPropertyValue(dep, out v);
            return JsonLogic.IsBlank(v) ? null : JsonLogic.ToText(v);
        }).ToList();

        var parameters = ds.Parameters ?? new Dictionary<string, string>();
        var cacheKey = $"{ds.Code}|{string.Join("&", parameters.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"))}|{string.Join("/", parents)}";
        if (!cache.TryGetValue(cacheKey, out var options))
        {
            options = await provider.GetOptionsAsync(new DataSourceQuery(parameters, parents, null, actor), ct).ConfigureAwait(false);
            cache[cacheKey] = options;
        }

        string? LabelOf(JsonNode? v) => options.FirstOrDefault(o => o.Value == JsonLogic.ToText(v))?.Label;

        if (value is JsonArray arr)
        {
            var labels = new JsonArray();
            foreach (var item in arr)
            {
                var label = LabelOf(item);
                if (label is null) AddError(errors, path, $"{field.Label} 含不存在的選項：{JsonLogic.ToText(item)}");
                labels.Add(label ?? JsonLogic.ToText(item));
            }
            target[labelKey] = labels;
        }
        else
        {
            var label = LabelOf(value);
            if (label is null) AddError(errors, path, $"{field.Label} 的選項不存在。");
            target[labelKey] = label ?? JsonLogic.ToText(value);
        }
    }

    private static void AddError(Dictionary<string, List<string>>? errors, string key, string message)
    {
        if (errors is null) return;
        if (!errors.TryGetValue(key, out var list)) errors[key] = list = [];
        if (!list.Contains(message)) list.Add(message);
    }
}
