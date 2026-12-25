using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;

namespace SGSFramework.DynamicForms.Engine;

/// <summary>欄位執行期狀態。</summary>
public readonly record struct FieldState(bool Visible, bool Required, bool Readonly)
{
    public static readonly FieldState Default = new(true, false, false);
}

/// <summary>整張表單的欄位狀態；明細儲存格以 <see cref="FormPaths.Cell"/> 為鍵。</summary>
public sealed class FormState
{
    public Dictionary<string, FieldState> Fields { get; } = new(StringComparer.Ordinal);

    public FieldState this[string path] => Fields.TryGetValue(path, out var s) ? s : FieldState.Default;
}

/// <summary>錯誤鍵慣例。</summary>
public static class FormPaths
{
    /// <summary>整張表單層級的錯誤鍵。</summary>
    public const string FormLevel = "_form";

    public static string Cell(string repeaterKey, int rowIndex, string columnKey) => $"{repeaterKey}[{rowIndex}].{columnKey}";

    public static string LabelKey(string key) => key + FormBuilderCompiler.LabelSuffix;
}

/// <summary>表單處理結果。</summary>
public sealed class FormProcessResult
{
    public required JsonObject Data { get; init; }
    public required FormState State { get; init; }
    public Dictionary<string, List<string>> Errors { get; } = new(StringComparer.Ordinal);
    public bool IsValid => Errors.Count == 0;

    internal void AddError(string key, string message)
    {
        if (!Errors.TryGetValue(key, out var list)) Errors[key] = list = [];
        if (!list.Contains(message)) list.Add(message);
    }
}

/// <summary>
/// 評估上下文：{ form, row, async }。為避免每次評估都複製整份資料，表單資料以 attach / detach 方式掛上
/// （JsonNode 同時只能有一個父節點，Dispose 時一定要拆回）。
/// </summary>
internal sealed class EvalContext : IDisposable
{
    private readonly JsonObject _form;
    private readonly JsonObject? _async;
    public JsonObject Root { get; } = new();

    public EvalContext(JsonObject form, JsonObject? asyncResults)
    {
        _form = form;
        _async = asyncResults;
        Root["form"] = form;
        Root["async"] = asyncResults ?? new JsonObject();
    }

    public void SetRow(JsonObject? row) => Root["row"] = row?.DeepClone();

    public void Dispose()
    {
        Root.Remove("form");
        Root.Remove("async");
        Root.Remove("row");
        GC.KeepAlive(_form);
        GC.KeepAlive(_async);
    }
}

/// <summary>
/// 動態表單引擎：正規化、公式重算、狀態評估、清除隱藏欄位、驗證。
/// 前端即時連動與後端送出驗證呼叫同一組方法，結果一致。
/// </summary>
public static class FormEngine
{
    public const int MaxRows = 500;
    public const int MaxTextLength = 10_000;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    // ================= 初始資料 =================

    /// <summary>
    /// 依預設值建立新表單資料，並計算公式。預設值為 <c>@today</c>／<c>@now</c> 時以 <paramref name="clock"/> 帶入當下時間
    /// （後端務必傳入注入的 TimeProvider；未傳入時使用系統時鐘，僅供前端預覽）。
    /// </summary>
    public static JsonObject CreateInitialData(FormSchema schema, TimeProvider? clock = null)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var data = new JsonObject();
        foreach (var field in schema.AllFields().Where(f => f.HasValue))
        {
            if (field.Component == FieldComponent.Repeater)
            {
                var rows = new JsonArray();
                for (int i = 0; i < (field.MinRows ?? 0); i++) rows.Add(CreateRow(field, clock));
                data[field.Key] = rows;
            }
            else
            {
                data[field.Key] = DefaultValueTokens.Resolve(field, now);
            }
        }
        Recalculate(schema, data);
        return data;
    }

    public static JsonObject CreateRow(FormField repeater, TimeProvider? clock = null)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var row = new JsonObject();
        foreach (var col in repeater.Columns ?? []) row[col.Key] = DefaultValueTokens.Resolve(col, now);
        return row;
    }

    // ================= 完整處理（後端送出用） =================

    /// <summary>
    /// 後端送出管線：正規化（白名單）→ 重算公式 → 評估狀態 → 清除隱藏欄位 → 再重算 → 驗證。
    /// <paramref name="asyncResults"/> 為 null 時略過需要非同步函式的規則（前端預檢）。
    /// <paramref name="previous"/> 為既有草稿已儲存的資料；<paramref name="clock"/> 為伺服器時鐘。
    /// 兩者用於「預設值為 @today／@now 且唯讀」的欄位：一律由伺服器決定值（沿用草稿原值，否則取當下時間），
    /// 忽略前端送來的內容，避免唯讀的建立日期被竄改。
    /// </summary>
    public static FormProcessResult Process(FormSchema schema, JsonObject? raw, JsonObject? asyncResults = null, bool validate = true,
        JsonObject? previous = null, TimeProvider? clock = null)
    {
        var normalizeErrors = new List<(string, string)>();
        var data = Normalize(schema, raw, normalizeErrors);

        Recalculate(schema, data);
        var state = EvaluateState(schema, data, asyncResults);
        EnforceSystemDefaults(schema, data, state, previous, (clock ?? TimeProvider.System).GetUtcNow());
        ClearHidden(schema, data, state);
        Recalculate(schema, data);
        state = EvaluateState(schema, data, asyncResults);

        var result = new FormProcessResult { Data = data, State = state };
        foreach (var (k, m) in normalizeErrors) result.AddError(k, m);
        if (validate) Validate(schema, data, state, asyncResults, result);
        return result;
    }

    /// <summary>唯讀且使用 @today／@now 的欄位：值由伺服器決定（草稿原值優先，否則當下時間）。</summary>
    private static void EnforceSystemDefaults(FormSchema schema, JsonObject data, FormState state, JsonObject? previous, DateTimeOffset now)
    {
        foreach (var field in schema.AllFields())
        {
            if (!DefaultValueTokens.IsActive(field)) continue;
            if (!state.Fields.TryGetValue(field.Key, out var fs) || !fs.Readonly) continue;

            JsonNode? kept = null;
            previous?.TryGetPropertyValue(field.Key, out kept);
            data[field.Key] = JsonLogic.IsNull(kept) ? DefaultValueTokens.Resolve(field, now) : kept!.DeepClone();
        }
    }

    // ================= 正規化 =================

    /// <summary>只保留 Schema 定義的欄位並轉為正確型別；未定義的鍵（含 *_label）一律丟棄。</summary>
    public static JsonObject Normalize(FormSchema schema, JsonObject? raw, List<(string Key, string Message)> errors)
    {
        var data = new JsonObject();
        foreach (var field in schema.AllFields().Where(f => f.HasValue))
        {
            raw ??= [];
            raw.TryGetPropertyValue(field.Key, out var value);
            if (field.Component == FieldComponent.Repeater)
            {
                var rows = new JsonArray();
                if (value is JsonArray arr)
                {
                    if (arr.Count > Math.Min(field.MaxRows ?? MaxRows, MaxRows))
                        errors.Add((field.Key, $"{field.Label} 最多 {Math.Min(field.MaxRows ?? MaxRows, MaxRows)} 列。"));
                    int index = 0;
                    foreach (var item in arr.Take(MaxRows))
                    {
                        var row = new JsonObject();
                        var source = item as JsonObject;
                        foreach (var col in field.Columns ?? [])
                        {
                            JsonNode? cell = null;
                            source?.TryGetPropertyValue(col.Key, out cell);
                            row[col.Key] = Coerce(col, cell, FormPaths.Cell(field.Key, index, col.Key), errors);
                        }
                        rows.Add(row);
                        index++;
                    }
                }
                else if (!JsonLogic.IsNull(value))
                {
                    errors.Add((field.Key, $"{field.Label} 格式錯誤。"));
                }
                data[field.Key] = rows;
            }
            else
            {
                data[field.Key] = Coerce(field, value, field.Key, errors);
            }
        }
        return data;
    }

    private static JsonNode? Coerce(FormField field, JsonNode? value, string path, List<(string, string)> errors)
    {
        if (JsonLogic.IsNull(value)) return null;
        switch (field.Component)
        {
            case FieldComponent.Number:
            case FieldComponent.Formula:
                {
                    if (value is JsonValue jv && jv.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(jv.GetValue<string>()))
                        return null;
                    var n = value is JsonValue ? JsonLogic.ToNumber(value) : null;
                    if (n is null) { errors.Add((path, $"{field.Label} 必須是數字。")); return null; }
                    return JsonLogic.Num(n.Value);
                }
            case FieldComponent.Checkbox:
                {
                    if (value is JsonValue jv)
                    {
                        var kind = jv.GetValueKind();
                        if (kind is JsonValueKind.True or JsonValueKind.False) return JsonValue.Create(kind == JsonValueKind.True);
                        var text = JsonLogic.ToText(jv).Trim().ToLowerInvariant();
                        if (text is "true" or "1") return JsonValue.Create(true);
                        if (text is "false" or "0" or "") return JsonValue.Create(false);
                    }
                    errors.Add((path, $"{field.Label} 格式錯誤。"));
                    return null;
                }
            case FieldComponent.MultiSelect:
            case FieldComponent.FileUpload:
                {
                    var list = new JsonArray();
                    IEnumerable<JsonNode?> items = value is JsonArray arr ? arr : new JsonNode?[] { value };
                    foreach (var item in items)
                    {
                        if (item is not JsonValue) { errors.Add((path, $"{field.Label} 格式錯誤。")); return null; }
                        var text = JsonLogic.ToText(item).Trim();
                        if (text.Length > 0 && !list.Any(x => JsonLogic.ToText(x) == text)) list.Add(text);
                    }
                    return list;
                }
            case FieldComponent.Date:
                {
                    var text = value is JsonValue ? JsonLogic.ToText(value).Trim() : string.Empty;
                    if (text.Length == 0) return null;
                    if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        return JsonValue.Create(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    errors.Add((path, $"{field.Label} 日期格式錯誤。"));
                    return null;
                }
            case FieldComponent.DateTime:
                {
                    var text = value is JsonValue ? JsonLogic.ToText(value).Trim() : string.Empty;
                    if (text.Length == 0) return null;
                    if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        return JsonValue.Create(d.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture));
                    errors.Add((path, $"{field.Label} 日期時間格式錯誤。"));
                    return null;
                }
            default:
                {
                    if (value is not JsonValue) { errors.Add((path, $"{field.Label} 格式錯誤。")); return null; }
                    var text = JsonLogic.ToText(value);
                    if (text.Length > MaxTextLength) { errors.Add((path, $"{field.Label} 超過長度上限。")); text = text[..MaxTextLength]; }
                    return text.Length == 0 ? null : JsonValue.Create(text);
                }
        }
    }

    // ================= 公式 =================

    /// <summary>依編譯時的拓撲順序重算所有公式（含明細逐列），並套用精度 / 修約。</summary>
    public static void Recalculate(FormSchema schema, JsonObject data)
    {
        if (schema.FormulaOrder.Count == 0) return;
        var top = schema.AllFields().ToDictionary(f => f.Key, StringComparer.Ordinal);

        using var ctx = new EvalContext(data, null);
        foreach (var node in schema.FormulaOrder)
        {
            var dot = node.IndexOf('.');
            if (dot < 0)
            {
                if (!top.TryGetValue(node, out var field) || field.Formula is null) continue;
                ctx.SetRow(null);
                data[node] = Round(field, SafeApply(field.Formula, ctx.Root));
            }
            else
            {
                var repeaterKey = node[..dot];
                var colKey = node[(dot + 1)..];
                if (!top.TryGetValue(repeaterKey, out var repeater)) continue;
                var col = repeater.Columns?.FirstOrDefault(c => c.Key == colKey);
                if (col?.Formula is null || data[repeaterKey] is not JsonArray rows) continue;
                foreach (var row in rows.OfType<JsonObject>())
                {
                    ctx.SetRow(row);
                    row[colKey] = Round(col, SafeApply(col.Formula, ctx.Root));
                }
            }
        }
    }

    private static JsonNode? SafeApply(JsonNode rule, JsonNode data)
    {
        try { return JsonLogic.Apply(rule, data); }
        catch (JsonLogicException) { return null; }
    }

    private static JsonNode? Round(FormField field, JsonNode? value)
    {
        if (JsonLogic.IsNull(value)) return null;
        var n = JsonLogic.ToNumber(value);
        if (n is null) return value is JsonValue ? value : null;
        return field.Precision is { } p ? JsonLogic.Num(SgsRounding.Round(n.Value, p, field.Rounding ?? RoundingMode.HalfUp)) : JsonLogic.Num(n.Value);
    }

    // ================= 狀態 =================

    public static FormState EvaluateState(FormSchema schema, JsonObject data, JsonObject? asyncResults = null)
    {
        var state = new FormState();
        using var ctx = new EvalContext(data, asyncResults);
        foreach (var field in schema.AllFields())
        {
            ctx.SetRow(null);
            var fs = Evaluate(field, ctx.Root);
            state.Fields[field.Key] = fs;

            if (field.Component == FieldComponent.Repeater && data[field.Key] is JsonArray rows)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ctx.SetRow(rows[i] as JsonObject);
                    foreach (var col in field.Columns ?? [])
                    {
                        var cs = Evaluate(col, ctx.Root);
                        // 整個明細隱藏或唯讀時，儲存格跟著隱藏 / 唯讀
                        state.Fields[FormPaths.Cell(field.Key, i, col.Key)] =
                            cs with { Visible = cs.Visible && fs.Visible, Readonly = cs.Readonly || fs.Readonly };
                    }
                }
            }
        }
        return state;
    }

    private static FieldState Evaluate(FormField field, JsonNode ctx)
    {
        var rules = field.Rules;
        bool visible = rules?.Visible is null || SafeTruthy(rules.Visible, ctx, true);
        bool required = rules?.Required is not null && SafeTruthy(rules.Required, ctx, false);
        bool readOnly = field.Component == FieldComponent.Formula || (rules?.Readonly is not null && SafeTruthy(rules.Readonly, ctx, false));
        return new FieldState(visible, required, readOnly);
    }

    private static bool SafeTruthy(JsonNode rule, JsonNode ctx, bool fallback)
    {
        try { return JsonLogic.Truthy(rule, ctx); }
        catch (JsonLogicException) { return fallback; }
    }

    /// <summary>清除隱藏欄位的殘值，避免隱藏資料被送出或影響計算。</summary>
    public static void ClearHidden(FormSchema schema, JsonObject data, FormState state)
    {
        foreach (var field in schema.AllFields().Where(f => f.HasValue))
        {
            if (!state[field.Key].Visible)
            {
                data[field.Key] = field.Component == FieldComponent.Repeater ? new JsonArray() : null;
                data.Remove(FormPaths.LabelKey(field.Key));
                continue;
            }
            if (field.Component == FieldComponent.Repeater && data[field.Key] is JsonArray rows)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] is not JsonObject row) continue;
                    foreach (var col in field.Columns ?? [])
                    {
                        if (state[FormPaths.Cell(field.Key, i, col.Key)].Visible) continue;
                        row[col.Key] = null;
                        row.Remove(FormPaths.LabelKey(col.Key));
                    }
                }
            }
        }
    }

    // ================= 驗證 =================

    /// <summary>
    /// 驗證：必填、長度、Regex、數值範圍與小數位數、靜態選項、明細列數、跨欄位規則。
    /// 資料來源選項的合法性由後端 provider 另行檢查（前端無法得知全部選項）。
    /// </summary>
    public static Dictionary<string, List<string>> Validate(FormSchema schema, JsonObject data, FormState state, JsonObject? asyncResults = null)
    {
        var result = new FormProcessResult { Data = data, State = state };
        Validate(schema, data, state, asyncResults, result);
        return result.Errors;
    }

    /// <summary>只驗證指定步驟的欄位（精靈「下一步」用）。</summary>
    public static Dictionary<string, List<string>> ValidateStep(FormSchema schema, FormStep step, JsonObject data, FormState state)
    {
        var result = new FormProcessResult { Data = data, State = state };
        foreach (var field in step.Fields) ValidateField(field, data, state, result);
        return result.Errors;
    }

    private static void Validate(FormSchema schema, JsonObject data, FormState state, JsonObject? asyncResults, FormProcessResult result)
    {
        foreach (var field in schema.AllFields()) ValidateField(field, data, state, result);

        using var ctx = new EvalContext(data, asyncResults);
        foreach (var rule in schema.ValidationRules)
        {
            if (rule.AsyncFunctions.Count > 0 && asyncResults is null) continue;
            if (!string.IsNullOrEmpty(rule.TargetField) && !state[rule.TargetField].Visible) continue;
            bool failed;
            try { failed = JsonLogic.Truthy(rule.Condition, ctx.Root); }
            catch (JsonLogicException) { failed = false; }
            if (failed) result.AddError(string.IsNullOrEmpty(rule.TargetField) ? FormPaths.FormLevel : rule.TargetField, rule.ErrorMessage);
        }
    }

    private static void ValidateField(FormField field, JsonObject data, FormState state, FormProcessResult result)
    {
        if (!field.HasValue) return;
        var fs = state[field.Key];
        if (!fs.Visible) return;

        if (field.Component == FieldComponent.Repeater)
        {
            var rows = data[field.Key] as JsonArray ?? [];
            if (fs.Required && rows.Count == 0) result.AddError(field.Key, $"{field.Label} 至少需要一列。");
            if (field.MinRows is { } min && rows.Count < min) result.AddError(field.Key, $"{field.Label} 至少需要 {min} 列。");
            if (field.MaxRows is { } max && rows.Count > max) result.AddError(field.Key, $"{field.Label} 最多 {max} 列。");
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i] is not JsonObject row) continue;
                foreach (var col in field.Columns ?? [])
                {
                    var path = FormPaths.Cell(field.Key, i, col.Key);
                    var cs = state[path];
                    if (cs.Visible) ValidateValue(col, row[col.Key], cs, path, $"第 {i + 1} 列 {col.Label}", result);
                }
            }
            return;
        }

        ValidateValue(field, data[field.Key], fs, field.Key, field.Label, result);
    }

    private static void ValidateValue(FormField field, JsonNode? value, FieldState fs, string path, string label, FormProcessResult result)
    {
        if (JsonLogic.IsBlank(value) || (field.Component == FieldComponent.Checkbox && fs.Required && !JsonLogic.IsTruthy(value)))
        {
            if (fs.Required && field.Component != FieldComponent.Formula) result.AddError(path, $"{label} 為必填欄位。");
            return;
        }

        var v = field.Validation;
        switch (field.Component)
        {
            case FieldComponent.Number:
            case FieldComponent.Formula:
                {
                    var n = JsonLogic.ToNumber(value);
                    if (n is null) { result.AddError(path, $"{label} 必須是數字。"); return; }
                    if (v?.Min is { } min && n < min) result.AddError(path, $"{label} 不可小於 {min.ToString(CultureInfo.InvariantCulture)}。");
                    if (v?.Max is { } max && n > max) result.AddError(path, $"{label} 不可大於 {max.ToString(CultureInfo.InvariantCulture)}。");
                    if (field.Component == FieldComponent.Number && field.Precision is { } p && Scale(n.Value) > p)
                        result.AddError(path, p == 0 ? $"{label} 必須是整數。" : $"{label} 最多 {p} 位小數。");
                    break;
                }
            case FieldComponent.Text:
            case FieldComponent.TextArea:
                {
                    var text = JsonLogic.ToText(value);
                    if (v?.MinLength is { } minLen && text.Length < minLen) result.AddError(path, $"{label} 至少 {minLen} 個字。");
                    if (v?.MaxLength is { } maxLen && text.Length > maxLen) result.AddError(path, $"{label} 最多 {maxLen} 個字。");
                    if (!string.IsNullOrEmpty(v?.Pattern))
                    {
                        try
                        {
                            if (!Regex.IsMatch(text, v.Pattern, RegexOptions.None, RegexTimeout))
                                result.AddError(path, string.IsNullOrWhiteSpace(v.PatternMessage) ? $"{label} 格式不正確。" : v.PatternMessage);
                        }
                        catch (RegexMatchTimeoutException) { result.AddError(path, $"{label} 格式檢查逾時。"); }
                        catch (ArgumentException) { result.AddError(path, $"{label} 格式規則設定錯誤。"); }
                    }
                    break;
                }
            case FieldComponent.Select:
            case FieldComponent.Radio:
                if (field.DataSource is null && field.Options is { } opts && opts.All(o => o.Value != JsonLogic.ToText(value)))
                    result.AddError(path, $"{label} 的選項不存在。");
                break;
            case FieldComponent.MultiSelect:
                if (field.DataSource is null && field.Options is { } mopts && value is JsonArray selected
                    && selected.Any(s => mopts.All(o => o.Value != JsonLogic.ToText(s))))
                    result.AddError(path, $"{label} 含不存在的選項。");
                break;
        }
    }

    private static int Scale(decimal d) => (int)((decimal.GetBits(d / 1.0000000000000000000000000000m)[3] >> 16) & 0xFF);

    // ================= 選項標籤快照 =================

    /// <summary>為靜態選項欄位寫入 *_label 快照（選項日後改名或下架時，歷史單據仍顯示當時文字）。</summary>
    public static void ApplyStaticLabels(FormSchema schema, JsonObject data)
    {
        foreach (var field in schema.AllFields())
        {
            if (field.Component == FieldComponent.Repeater && data[field.Key] is JsonArray rows)
            {
                foreach (var row in rows.OfType<JsonObject>())
                    foreach (var col in field.Columns ?? [])
                        ApplyLabel(col, row);
            }
            else
            {
                ApplyLabel(field, data);
            }
        }
    }

    private static void ApplyLabel(FormField field, JsonObject target)
    {
        if (field.Options is not { Count: > 0 } opts || field.DataSource is not null) return;
        var value = target[field.Key];
        var labelKey = FormPaths.LabelKey(field.Key);
        if (JsonLogic.IsBlank(value)) { target.Remove(labelKey); return; }

        string LabelOf(JsonNode? v) => opts.FirstOrDefault(o => o.Value == JsonLogic.ToText(v))?.Label ?? JsonLogic.ToText(v);
        target[labelKey] = value is JsonArray arr
            ? new JsonArray([.. arr.Select(v => (JsonNode?)JsonValue.Create(LabelOf(v)))])
            : JsonValue.Create(LabelOf(value));
    }
}
