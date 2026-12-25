using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SGSFramework.DynamicForms.Engine;
using SGSFramework.DynamicForms.Logic;
using SGSFramework.DynamicForms.Schema;

namespace SGSFramework.DynamicForms.Builder;

/// <summary>編譯錯誤；Path 例如 "steps[0].fields[2]"、"field:amount"、"rule:r1"。</summary>
public sealed record FormCompileError(string Path, string Message);

public sealed record FormCompileResult(FormSchema? Schema, IReadOnlyList<FormCompileError> Errors)
{
    public bool Success => Errors.Count == 0 && Schema is not null;
}

/// <summary>編譯選項：後端提供已登記的資料來源與非同步函式名稱，用來擋掉不存在的引用；前端預覽可留空（不檢查）。</summary>
public sealed class FormCompileOptions
{
    public IReadOnlySet<string>? KnownDataSources { get; init; }
    public IReadOnlySet<string>? KnownAsyncFunctions { get; init; }
}

/// <summary>
/// 設計器模型 → 執行期 Schema。後端發佈時一律重新編譯，不信任前端送來的 SchemaJson。
/// 檢查：欄位鍵格式與唯一性、條件 / 公式引用存在、公式循環、選項、資料來源、Regex、數值範圍。
/// </summary>
public static class FormBuilderCompiler
{
    /// <summary>保留字：評估上下文的根節點名稱。</summary>
    public static readonly IReadOnlySet<string> ReservedKeys =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "form", "row", "async", "user", "id" };

    public const string LabelSuffix = "_label";

    private static readonly HashSet<FieldComponent> OptionComponents =
        [FieldComponent.Select, FieldComponent.MultiSelect, FieldComponent.Radio];

    private static readonly HashSet<FieldComponent> ColumnForbidden =
        [FieldComponent.Repeater, FieldComponent.Signature, FieldComponent.Label];

    public static FormCompileResult Compile(FormBuilderModel model, FormCompileOptions? options = null)
    {
        options ??= new FormCompileOptions();
        var errors = new List<FormCompileError>();
        void Error(string path, string message) => errors.Add(new(path, message));

        if (string.IsNullOrWhiteSpace(model.Title)) Error("title", "表單標題不可空白。");
        if (model.Steps.Count == 0) Error("steps", "表單至少需要一個步驟。");

        // ---- 欄位鍵登記 ----
        var topLevel = new Dictionary<string, BuilderField>(StringComparer.Ordinal);
        for (int s = 0; s < model.Steps.Count; s++)
        {
            for (int f = 0; f < model.Steps[s].Fields.Count; f++)
            {
                var field = model.Steps[s].Fields[f];
                var path = $"steps[{s}].fields[{f}]";
                if (!CheckKey(field.Key, path, Error)) continue;
                if (!topLevel.TryAdd(field.Key, field)) Error(path, $"欄位鍵重複：{field.Key}");
            }
        }

        var schema = new FormSchema
        {
            FormCode = model.FormCode,
            Title = model.Title.Trim(),
            Description = model.Description,
        };

        var formulaNodes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var stepIds = new HashSet<string>(StringComparer.Ordinal);

        for (int s = 0; s < model.Steps.Count; s++)
        {
            var step = model.Steps[s];
            var stepId = string.IsNullOrWhiteSpace(step.Id) ? $"step{s + 1}" : step.Id.Trim();
            if (!stepIds.Add(stepId)) stepId = $"{stepId}_{s + 1}";
            var compiledStep = new FormStep { Id = stepId, Title = string.IsNullOrWhiteSpace(step.Title) ? $"步驟 {s + 1}" : step.Title.Trim() };

            var topScope = new Scope(topLevel, null);
            for (int f = 0; f < step.Fields.Count; f++)
            {
                var field = step.Fields[f];
                var path = $"field:{field.Key}";
                var compiled = CompileField(field, path, topScope, options, formulaNodes, Error);

                if (field.Component == FieldComponent.Repeater)
                {
                    var columns = field.Columns ?? [];
                    if (columns.Count == 0) Error(path, "明細子表至少需要一個欄位。");
                    var columnMap = new Dictionary<string, BuilderField>(StringComparer.Ordinal);
                    foreach (var col in columns)
                    {
                        var colPath = $"{path}.{col.Key}";
                        if (!CheckKey(col.Key, colPath, Error)) continue;
                        if (!columnMap.TryAdd(col.Key, col)) Error(colPath, $"明細欄位鍵重複：{col.Key}");
                        if (ColumnForbidden.Contains(col.Component)) Error(colPath, $"明細子表不可包含 {col.Component} 欄位。");
                    }
                    var rowScope = new Scope(topLevel, (field.Key, columnMap));
                    compiled.Columns = columns
                        .Where(c => columnMap.TryGetValue(c.Key, out var registered) && ReferenceEquals(registered, c))
                        .Select(c => CompileField(c, $"{path}.{c.Key}", rowScope, options, formulaNodes, Error))
                        .ToList();
                    if (field.MinRows is < 0 || field.MaxRows is < 0 || field.MinRows > field.MaxRows)
                        Error(path, "列數上下限設定錯誤。");
                }
                compiledStep.Fields.Add(compiled);
            }
            schema.Steps.Add(compiledStep);
        }

        // ---- 跨欄位驗證規則 ----
        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        for (int r = 0; r < model.ValidationRules.Count; r++)
        {
            var rule = model.ValidationRules[r];
            var id = string.IsNullOrWhiteSpace(rule.Id) ? $"rule{r + 1}" : rule.Id.Trim();
            var path = $"rule:{id}";
            if (!ruleIds.Add(id)) Error(path, $"規則代碼重複：{id}");
            if (!string.IsNullOrEmpty(rule.TargetField) && !topLevel.ContainsKey(rule.TargetField))
                Error(path, $"規則目標欄位不存在：{rule.TargetField}");
            if (string.IsNullOrWhiteSpace(rule.ErrorMessage)) Error(path, "請填寫錯誤訊息。");
            try
            {
                var parsed = FormulaParser.Parse(rule.ErrorWhen, new Scope(topLevel, null));
                foreach (var fn in parsed.AsyncFunctions)
                    if (options.KnownAsyncFunctions is { } known && !known.Contains(fn))
                        Error(path, $"非同步函式未登記：{fn}");
                schema.ValidationRules.Add(new FormValidationRule
                {
                    Id = id,
                    TargetField = rule.TargetField,
                    Condition = parsed.Logic,
                    ErrorMessage = rule.ErrorMessage.Trim(),
                    AsyncFunctions = [.. parsed.AsyncFunctions.Order(StringComparer.Ordinal)],
                });
            }
            catch (FormulaException ex)
            {
                Error(path, ex.Message);
            }
        }

        // ---- 公式拓撲排序 ----
        schema.FormulaOrder = SortFormulas(formulaNodes, topLevel, Error);

        return new FormCompileResult(errors.Count == 0 ? schema : null, errors);
    }

    private static bool CheckKey(string key, string path, Action<string, string> error)
    {
        if (string.IsNullOrWhiteSpace(key) || !FormulaParser.IsIdentifier(key))
        {
            error(path, $"欄位鍵「{key}」格式錯誤：需英文字母開頭，僅含英數字與底線，最多 64 字。");
            return false;
        }
        if (ReservedKeys.Contains(key) || key.EndsWith(LabelSuffix, StringComparison.OrdinalIgnoreCase))
        {
            error(path, $"欄位鍵「{key}」為保留字。");
            return false;
        }
        return true;
    }

    private static FormField CompileField(
        BuilderField field, string path, Scope scope, FormCompileOptions options,
        Dictionary<string, HashSet<string>> formulaNodes, Action<string, string> error)
    {
        var compiled = new FormField
        {
            Key = field.Key,
            Label = field.Label?.Trim() ?? string.Empty,
            Component = field.Component,
            Placeholder = field.Placeholder,
            HelpText = field.HelpText,
            Width = Math.Clamp(field.Width, 1, 12),
            DefaultValue = field.DefaultValue?.DeepClone(),
            Options = field.Options?.Select(o => new FieldOption { Value = o.Value, Label = string.IsNullOrWhiteSpace(o.Label) ? o.Value : o.Label }).ToList(),
            DataSource = field.DataSource,
            Validation = field.Validation,
            Precision = field.Precision,
            Rounding = field.Rounding,
            Indexed = field.Indexed && field.Component is not (FieldComponent.Repeater or FieldComponent.Label
                or FieldComponent.FileUpload or FieldComponent.Signature),
            MinRows = field.MinRows,
            MaxRows = field.MaxRows,
        };

        if (string.IsNullOrWhiteSpace(compiled.Label)) error(path, "欄位標籤不可空白。");
        if (field.Precision is < 0 or > 10) error(path, "精度需介於 0~10。");

        // 預設值特殊代碼（@today／@now）只能用在日期類欄位，避免把代碼文字原樣寫入資料
        if (DefaultValueTokens.TryGetToken(field.DefaultValue, out var defaultToken) &&
            !DefaultValueTokens.IsSupported(field.Component, defaultToken))
            error(path, defaultToken == DefaultValueTokens.Now
                ? "預設值 @now 僅適用於「日期時間」欄位。"
                : "預設值 @today 僅適用於「日期」或「日期時間」欄位。");

        // 選項
        if (OptionComponents.Contains(field.Component))
        {
            if (field.DataSource is null && (field.Options is null || field.Options.Count == 0))
                error(path, "選項欄位需設定靜態選項或資料來源。");
            if (field.Options is { Count: > 0 } opts && opts.Select(o => o.Value).Distinct(StringComparer.Ordinal).Count() != opts.Count)
                error(path, "選項值重複。");
            if (field.Options?.Any(o => string.IsNullOrEmpty(o.Value)) == true) error(path, "選項值不可空白。");
        }

        // 資料來源
        if (field.DataSource is { } ds)
        {
            if (string.IsNullOrWhiteSpace(ds.Code)) error(path, "資料來源代碼不可空白。");
            else if (options.KnownDataSources is { } known && !known.Contains(ds.Code))
                error(path, $"資料來源未登記：{ds.Code}");
            foreach (var dep in ds.DependsOn)
                if (!scope.Exists(dep)) error(path, $"級聯父欄位不存在：{dep}");
        }

        // 驗證設定
        if (field.Validation is { } v)
        {
            if (v.MinLength > v.MaxLength) error(path, "最短長度不可大於最長長度。");
            if (v.Min > v.Max) error(path, "最小值不可大於最大值。");
            if (!string.IsNullOrEmpty(v.Pattern))
            {
                try { _ = new Regex(v.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException) { error(path, "正規表示式格式錯誤。"); }
            }
        }

        // 狀態規則
        var rules = new FieldRules
        {
            Visible = CompileCondition(field.VisibleWhen, scope, path, error),
            Required = CompileCondition(field.RequiredWhen, scope, path, error) ?? (field.Required ? JsonValue.Create(true) : null),
            Readonly = CompileCondition(field.ReadonlyWhen, scope, path, error) ?? (field.Readonly ? JsonValue.Create(true) : null),
        };
        compiled.Rules = rules.Visible is null && rules.Required is null && rules.Readonly is null ? null : rules;

        // 公式
        if (field.Component == FieldComponent.Formula)
        {
            if (string.IsNullOrWhiteSpace(field.FormulaText))
            {
                error(path, "計算欄位需設定公式。");
            }
            else
            {
                try
                {
                    var parsed = FormulaParser.Parse(field.FormulaText, scope);
                    if (parsed.AsyncFunctions.Count > 0) error(path, "計算欄位不可使用 ASYNC。");
                    compiled.Formula = parsed.Logic;
                    formulaNodes[scope.NodeId(field.Key)] = new HashSet<string>(parsed.Dependencies, StringComparer.Ordinal);
                }
                catch (FormulaException ex)
                {
                    error(path, $"公式錯誤：{ex.Message}");
                }
            }
        }

        return compiled;
    }

    private static JsonNode? CompileCondition(ConditionGroup? group, Scope scope, string path, Action<string, string> error)
    {
        if (group is null || group.IsEmpty) return null;

        var items = new JsonArray();
        foreach (var leaf in group.Conditions)
        {
            if (string.IsNullOrWhiteSpace(leaf.Field))
            {
                error(path, "有一列條件尚未選擇欄位，請選擇欄位或刪除該列條件。");
                continue;
            }
            if (!scope.TryResolvePath(leaf.Field, out var left))
            {
                error(path, $"條件引用的欄位不存在：{leaf.Field}");
                continue;
            }
            JsonNode leftVar = new JsonObject { ["var"] = left };
            JsonNode? right;
            if (leaf.ValueType == ConditionValueType.Field)
            {
                var other = JsonLogic.ToText(leaf.Value);
                if (string.IsNullOrWhiteSpace(other))
                {
                    error(path, "有一列條件選擇了「比較欄位」，但尚未選擇要比較的欄位。");
                    continue;
                }
                if (!scope.TryResolvePath(other, out var rightPath))
                {
                    error(path, $"條件比較的欄位不存在：{other}");
                    continue;
                }
                right = new JsonObject { ["var"] = rightPath };
            }
            else
            {
                right = leaf.Value?.DeepClone();
            }

            JsonNode node = leaf.Operator switch
            {
                ConditionOperator.Equals => Op("==", leftVar, right),
                ConditionOperator.NotEquals => Op("!=", leftVar, right),
                ConditionOperator.GreaterThan => Op(">", leftVar, right),
                ConditionOperator.GreaterThanOrEqual => Op(">=", leftVar, right),
                ConditionOperator.LessThan => Op("<", leftVar, right),
                ConditionOperator.LessThanOrEqual => Op("<=", leftVar, right),
                ConditionOperator.Contains => Op("in", right, leftVar),
                ConditionOperator.NotContains => new JsonObject { ["!"] = Op("in", right, leftVar) },
                ConditionOperator.In => Op("in", leftVar, right is JsonArray ? right : new JsonArray(right)),
                ConditionOperator.IsEmpty => Op("empty", leftVar),
                ConditionOperator.IsNotEmpty => new JsonObject { ["!"] = Op("empty", leftVar) },
                _ => throw new ArgumentOutOfRangeException(nameof(leaf.Operator)),
            };
            items.Add(node);
        }
        foreach (var sub in group.SubGroups)
        {
            var compiled = CompileCondition(sub, scope, path, error);
            if (compiled is not null) items.Add(compiled);
        }

        if (items.Count == 0) return null;
        if (items.Count == 1)
        {
            var only = items[0]!;
            items.RemoveAt(0);
            return only;
        }
        return new JsonObject { [group.Combinator == ConditionCombinator.Or ? "or" : "and"] = items };
    }

    private static JsonObject Op(string op, params JsonNode?[] args) => new() { [op] = new JsonArray(args) };

    private static List<string> SortFormulas(
        Dictionary<string, HashSet<string>> nodes, Dictionary<string, BuilderField> topLevel, Action<string, string> error)
    {
        // 將相依展開為「公式節點 → 公式節點」：引用整個明細（COUNT）時，依賴該明細所有計算欄位
        var edges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (node, deps) in nodes)
        {
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dep in deps)
            {
                if (nodes.ContainsKey(dep)) targets.Add(dep);
                else if (topLevel.TryGetValue(dep, out var f) && f.Component == FieldComponent.Repeater)
                    foreach (var n in nodes.Keys.Where(k => k.StartsWith(dep + ".", StringComparison.Ordinal))) targets.Add(n);
            }
            edges[node] = targets;
        }

        var order = new List<string>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0=未訪, 1=處理中, 2=完成
        var reported = false;

        void Visit(string n, Stack<string> trail)
        {
            if (state.TryGetValue(n, out var st))
            {
                if (st == 1 && !reported)
                {
                    reported = true;
                    var cycle = trail.Reverse().SkipWhile(x => x != n).Append(n);
                    error($"field:{n}", $"公式循環參照：{string.Join(" → ", cycle)}");
                }
                return;
            }
            state[n] = 1;
            trail.Push(n);
            foreach (var d in edges[n].Order(StringComparer.Ordinal)) Visit(d, trail);
            trail.Pop();
            state[n] = 2;
            order.Add(n);
        }

        foreach (var n in edges.Keys.Order(StringComparer.Ordinal)) Visit(n, new Stack<string>());
        return order;
    }

    /// <summary>欄位引用範圍：頂層，或某個明細子表的同列欄位（同名時同列優先）。</summary>
    private sealed class Scope(
        Dictionary<string, BuilderField> topLevel,
        (string Key, Dictionary<string, BuilderField> Columns)? repeater) : IFormulaScope
    {
        public string NodeId(string key) => repeater is { } r ? $"{r.Key}.{key}" : key;

        public bool Exists(string key) =>
            (repeater is { } r && r.Columns.ContainsKey(key)) || topLevel.ContainsKey(key);

        public bool TryResolvePath(string key, out string path)
        {
            if (repeater is { } r && r.Columns.ContainsKey(key)) { path = $"row.{key}"; return true; }
            if (topLevel.TryGetValue(key, out var f) && f.Component is not (FieldComponent.Repeater or FieldComponent.Label))
            {
                path = $"form.{key}";
                return true;
            }
            path = string.Empty;
            return false;
        }

        public (string Path, string Node) ResolveScalar(string reference)
        {
            if (repeater is { } r && r.Columns.ContainsKey(reference)) return ($"row.{reference}", $"{r.Key}.{reference}");
            if (topLevel.TryGetValue(reference, out var f))
            {
                if (f.Component == FieldComponent.Repeater)
                    throw new FormulaException($"{{{reference}}} 是明細子表，請使用 {{{reference}.欄位}} 搭配 SUM / AVG 等函式。");
                if (f.Component == FieldComponent.Label) throw new FormulaException($"{{{reference}}} 是說明文字，沒有值。");
                return ($"form.{reference}", reference);
            }
            throw new FormulaException($"找不到欄位 {{{reference}}}。");
        }

        public (string ArrayPath, string Column, string Node) ResolveColumn(string reference)
        {
            var parts = reference.Split('.');
            if (parts.Length != 2) throw new FormulaException($"明細引用格式錯誤：{{{reference}}}");
            if (!topLevel.TryGetValue(parts[0], out var f) || f.Component != FieldComponent.Repeater)
                throw new FormulaException($"找不到明細子表 {{{parts[0]}}}。");
            if (f.Columns?.Any(c => c.Key == parts[1]) != true)
                throw new FormulaException($"明細子表 {parts[0]} 沒有欄位 {parts[1]}。");
            if (repeater is { } r && r.Key == parts[0])
                throw new FormulaException("明細欄位不可彙總自己所屬的子表。");
            return ($"form.{parts[0]}", parts[1], reference);
        }

        public (string ArrayPath, string Node) ResolveRepeater(string reference)
        {
            if (!topLevel.TryGetValue(reference, out var f) || f.Component != FieldComponent.Repeater)
                throw new FormulaException($"COUNT 的參數 {{{reference}}} 不是明細子表。");
            return ($"form.{reference}", reference);
        }
    }
}
