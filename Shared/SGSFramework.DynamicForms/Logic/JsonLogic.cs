using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SGSFramework.DynamicForms.Schema;

namespace SGSFramework.DynamicForms.Logic;

/// <summary>JSON Logic 評估失敗（未知運算子、巢狀過深、溢位等）。</summary>
public sealed class JsonLogicException(string message) : Exception(message);

/// <summary>
/// 輕量 JSON Logic 評估器（https://jsonlogic.com 相容子集 + SGS 自訂運算子）。
/// 前後端同源：WASM 與後端呼叫同一份程式碼，確保連動、公式與驗證結果一致。
/// 數值一律以 decimal 運算（避免浮點誤差影響實驗數據）；回傳的節點皆為新實例，可直接放入其他 JSON 樹。
/// </summary>
public static class JsonLogic
{
    /// <summary>最大巢狀深度；防止惡意或錯誤的 Schema 造成堆疊溢位。</summary>
    public const int MaxDepth = 64;

    /// <summary>支援的運算子（Schema 編譯時以此白名單檢查）。</summary>
    public static readonly IReadOnlySet<string> KnownOperators = new HashSet<string>(StringComparer.Ordinal)
    {
        "var", "missing", "missing_some", "if", "?:", "==", "===", "!=", "!==", "!", "!!", "or", "and",
        ">", ">=", "<", "<=", "max", "min", "+", "-", "*", "/", "%", "cat", "substr", "in", "merge",
        "map", "filter", "reduce", "all", "none", "some",
        // SGS 自訂
        "sum", "avg", "count", "minOf", "maxOf", "round", "empty", "dateDiff", "abs",
    };

    public static JsonNode? Apply(JsonNode? rule, JsonNode? data) => Eval(rule, data, 0);

    public static bool Truthy(JsonNode? rule, JsonNode? data) => IsTruthy(Apply(rule, data));

    /// <summary>判斷節點是否為運算（單一鍵的物件）。</summary>
    public static bool IsOperation(JsonNode? node, out string op, out List<JsonNode?> args)
    {
        if (node is JsonObject obj && obj.Count == 1)
        {
            var (key, raw) = obj.First();
            op = key;
            args = raw is JsonArray a ? a.ToList() : [raw];
            return true;
        }
        op = string.Empty;
        args = [];
        return false;
    }

    private static JsonNode? Eval(JsonNode? rule, JsonNode? data, int depth)
    {
        if (depth > MaxDepth) throw new JsonLogicException("JSON Logic 巢狀過深。");

        if (rule is null) return null;
        if (IsOperation(rule, out var op, out var args)) return Operate(op, args, data, depth + 1);
        if (rule is JsonArray arr)
        {
            var result = new JsonArray();
            foreach (var item in arr) result.Add(Eval(item, data, depth + 1));
            return result;
        }
        return rule.DeepClone();
    }

    private static JsonNode? Operate(string op, List<JsonNode?> args, JsonNode? data, int depth)
    {
        JsonNode? Arg(int i) => i < args.Count ? Eval(args[i], data, depth) : null;
        List<JsonNode?> All() => args.Select(a => Eval(a, data, depth)).ToList();

        switch (op)
        {
            case "var":
                {
                    var found = ResolveVar(data, Arg(0), out var exists);
                    if (exists && !IsNull(found)) return found!.DeepClone();
                    return args.Count > 1 ? Arg(1) : null;
                }
            case "missing":
                {
                    var keys = Flatten(All());
                    var missing = new JsonArray();
                    foreach (var k in keys)
                    {
                        var v = ResolveVar(data, k, out var exists);
                        if (!exists || IsBlank(v)) missing.Add(k?.DeepClone());
                    }
                    return missing;
                }
            case "missing_some":
                {
                    var need = ToNumber(Arg(0)) ?? 0;
                    var keys = Flatten([Arg(1)]);
                    var missing = new JsonArray();
                    foreach (var k in keys)
                    {
                        var v = ResolveVar(data, k, out var exists);
                        if (!exists || IsBlank(v)) missing.Add(k?.DeepClone());
                    }
                    return keys.Count - missing.Count >= need ? new JsonArray() : missing;
                }
            case "if":
            case "?:":
                {
                    int i = 0;
                    for (; i + 1 < args.Count; i += 2)
                        if (IsTruthy(Eval(args[i], data, depth))) return Eval(args[i + 1], data, depth);
                    return i < args.Count ? Eval(args[i], data, depth) : null;
                }
            case "==": return Bool(LooseEquals(Arg(0), Arg(1)));
            case "!=": return Bool(!LooseEquals(Arg(0), Arg(1)));
            case "===": return Bool(StrictEquals(Arg(0), Arg(1)));
            case "!==": return Bool(!StrictEquals(Arg(0), Arg(1)));
            case "!": return Bool(!IsTruthy(Arg(0)));
            case "!!": return Bool(IsTruthy(Arg(0)));
            case "or":
                {
                    JsonNode? last = null;
                    foreach (var a in args) { last = Eval(a, data, depth); if (IsTruthy(last)) return last; }
                    return last;
                }
            case "and":
                {
                    JsonNode? last = null;
                    foreach (var a in args) { last = Eval(a, data, depth); if (!IsTruthy(last)) return last; }
                    return last;
                }
            case ">": return Bool(Compare(Arg(0), Arg(1)) is > 0);
            case ">=": return Bool(Compare(Arg(0), Arg(1)) is >= 0);
            case "<":
                {
                    var a = Arg(0); var b = Arg(1);
                    if (args.Count >= 3) { var c = Arg(2); return Bool(Compare(a, b) is < 0 && Compare(b, c) is < 0); }
                    return Bool(Compare(a, b) is < 0);
                }
            case "<=":
                {
                    var a = Arg(0); var b = Arg(1);
                    if (args.Count >= 3) { var c = Arg(2); return Bool(Compare(a, b) is <= 0 && Compare(b, c) is <= 0); }
                    return Bool(Compare(a, b) is <= 0);
                }
            case "max":
            case "min":
                {
                    var nums = All().Select(ToNumber).ToList();
                    if (nums.Count == 0 || nums.Any(n => n is null)) return null;
                    return Num(op == "max" ? nums.Max()!.Value : nums.Min()!.Value);
                }
            case "+":
                {
                    decimal total = 0;
                    foreach (var v in All())
                    {
                        var n = ToNumber(v);
                        if (n is null) return null;
                        total = Checked(() => total + n.Value);
                    }
                    return Num(total);
                }
            case "*":
                {
                    if (args.Count == 0) return null;
                    decimal total = 1;
                    foreach (var v in All())
                    {
                        var n = ToNumber(v);
                        if (n is null) return null;
                        total = Checked(() => total * n.Value);
                    }
                    return Num(total);
                }
            case "-":
                {
                    var a = ToNumber(Arg(0));
                    if (args.Count == 1) return a is null ? null : Num(-a.Value);
                    var b = ToNumber(Arg(1));
                    return a is null || b is null ? null : Num(Checked(() => a.Value - b.Value));
                }
            case "/":
            case "%":
                {
                    var a = ToNumber(Arg(0)); var b = ToNumber(Arg(1));
                    if (a is null || b is null || b.Value == 0) return null;
                    return Num(Checked(() => op == "/" ? a.Value / b.Value : a.Value % b.Value));
                }
            case "abs":
                {
                    var a = ToNumber(Arg(0));
                    return a is null ? null : Num(Math.Abs(a.Value));
                }
            case "cat":
                return JsonValue.Create(string.Concat(All().Select(ToText)));
            case "substr":
                {
                    var s = ToText(Arg(0));
                    var start = (int)(ToNumber(Arg(1)) ?? 0);
                    if (start < 0) start = Math.Max(0, s.Length + start);
                    start = Math.Min(start, s.Length);
                    if (args.Count < 3) return JsonValue.Create(s[start..]);
                    var len = (int)(ToNumber(Arg(2)) ?? 0);
                    var end = len < 0 ? Math.Max(start, s.Length + len) : Math.Min(s.Length, start + len);
                    return JsonValue.Create(s[start..end]);
                }
            case "in":
                {
                    var needle = Arg(0); var hay = Arg(1);
                    return hay switch
                    {
                        JsonArray arr => Bool(arr.Any(x => LooseEquals(x, needle))),
                        JsonValue v when v.GetValueKind() == JsonValueKind.String =>
                            Bool(v.GetValue<string>().Contains(ToText(needle), StringComparison.Ordinal)),
                        _ => Bool(false),
                    };
                }
            case "merge":
                {
                    var result = new JsonArray();
                    foreach (var v in All())
                    {
                        if (v is JsonArray arr) foreach (var x in arr) result.Add(x?.DeepClone());
                        else result.Add(v);
                    }
                    return result;
                }
            case "map":
            case "filter":
            case "all":
            case "none":
            case "some":
                {
                    var arr = Arg(0) as JsonArray ?? [];
                    var logic = args.Count > 1 ? args[1] : null;
                    switch (op)
                    {
                        case "map":
                            {
                                var r = new JsonArray();
                                foreach (var x in arr) r.Add(Eval(logic, x, depth));
                                return r;
                            }
                        case "filter":
                            {
                                var r = new JsonArray();
                                foreach (var x in arr) if (IsTruthy(Eval(logic, x, depth))) r.Add(x?.DeepClone());
                                return r;
                            }
                        case "all":
                            return Bool(arr.Count > 0 && arr.All(x => IsTruthy(Eval(logic, x, depth))));
                        case "none":
                            return Bool(!arr.Any(x => IsTruthy(Eval(logic, x, depth))));
                        default:
                            return Bool(arr.Any(x => IsTruthy(Eval(logic, x, depth))));
                    }
                }
            case "reduce":
                {
                    var arr = Arg(0) as JsonArray ?? [];
                    var logic = args.Count > 1 ? args[1] : null;
                    var acc = Arg(2);
                    foreach (var x in arr)
                        acc = Eval(logic, new JsonObject { ["current"] = x?.DeepClone(), ["accumulator"] = acc }, depth);
                    return acc;
                }
            case "sum":
            case "avg":
            case "count":
            case "minOf":
            case "maxOf":
                {
                    var values = Pluck(Arg(0), args.Count > 1 ? ToText(Arg(1)) : null);
                    if (op == "count") return Num(values.Count(v => !IsBlank(v)));
                    var nums = values.Where(v => !IsBlank(v)).Select(ToNumber)
                        .Where(n => n is not null).Select(n => n!.Value).ToList();
                    return op switch
                    {
                        "sum" => Num(nums.Aggregate(0m, (a, b) => Checked(() => a + b))),
                        "avg" => nums.Count == 0 ? null : Num(Checked(() => nums.Sum() / nums.Count)),
                        "minOf" => nums.Count == 0 ? null : Num(nums.Min()),
                        _ => nums.Count == 0 ? null : Num(nums.Max()),
                    };
                }
            case "round":
                {
                    var v = ToNumber(Arg(0));
                    if (v is null) return null;
                    var digits = (int)(ToNumber(Arg(1)) ?? 0);
                    var mode = args.Count > 2 && Enum.TryParse<RoundingMode>(ToText(Arg(2)), true, out var m)
                        ? m : RoundingMode.HalfUp;
                    return Num(SgsRounding.Round(v.Value, digits, mode));
                }
            case "empty":
                return Bool(IsBlank(Arg(0)));
            case "dateDiff":
                {
                    if (!TryDate(Arg(0), out var from) || !TryDate(Arg(1), out var to)) return null;
                    var unit = args.Count > 2 ? ToText(Arg(2)).ToLowerInvariant() : "day";
                    var span = to - from;
                    return unit switch
                    {
                        "minute" => Num((decimal)Math.Floor(span.TotalMinutes)),
                        "hour" => Num((decimal)Math.Floor(span.TotalHours)),
                        "month" => Num((to.Year - from.Year) * 12 + to.Month - from.Month - (to.Day < from.Day ? 1 : 0)),
                        "year" => Num(to.Year - from.Year
                            - (to.Month < from.Month || (to.Month == from.Month && to.Day < from.Day) ? 1 : 0)),
                        _ => Num((decimal)Math.Floor(span.TotalDays)),
                    };
                }
            default:
                throw new JsonLogicException($"不支援的 JSON Logic 運算子：{op}");
        }
    }

    // ---------- 值處理 ----------

    /// <summary>依 JSON Logic 定義判斷真值：null、false、0、""、[] 為 false。</summary>
    public static bool IsTruthy(JsonNode? v) => v switch
    {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject => true,
        JsonValue jv => jv.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => false,
            JsonValueKind.String => jv.GetValue<string>().Length > 0,
            JsonValueKind.Number => ToNumber(jv) is { } n && n != 0,
            _ => true,
        },
        _ => true,
    };

    /// <summary>空值判斷：null、空白字串、空陣列。</summary>
    public static bool IsBlank(JsonNode? v) => v switch
    {
        null => true,
        JsonArray a => a.Count == 0,
        JsonValue jv when jv.GetValueKind() == JsonValueKind.Null => true,
        JsonValue jv when jv.GetValueKind() == JsonValueKind.String => string.IsNullOrWhiteSpace(jv.GetValue<string>()),
        _ => false,
    };

    /// <summary>轉為數值；null 視為 0（同 JavaScript Number(null)），無法轉換時回傳 null（NaN）。</summary>
    public static decimal? ToNumber(JsonNode? v)
    {
        if (v is null) return 0m;
        if (v is not JsonValue jv) return null;
        switch (jv.GetValueKind())
        {
            case JsonValueKind.Null: return 0m;
            case JsonValueKind.True: return 1m;
            case JsonValueKind.False: return 0m;
            case JsonValueKind.Number:
                if (jv.TryGetValue<decimal>(out var d)) return d;
                if (jv.TryGetValue<long>(out var l)) return l;
                if (jv.TryGetValue<int>(out var i)) return i;
                if (jv.TryGetValue<double>(out var dbl)) return double.IsFinite(dbl) ? SafeDecimal(dbl) : null;
                return decimal.TryParse(jv.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : null;
            case JsonValueKind.String:
                var s = jv.GetValue<string>().Trim();
                if (s.Length == 0) return 0m;
                return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            default: return null;
        }
    }

    public static string ToText(JsonNode? v) => v switch
    {
        null => string.Empty,
        JsonValue jv => jv.GetValueKind() switch
        {
            JsonValueKind.String => jv.GetValue<string>(),
            JsonValueKind.Null => string.Empty,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => ToNumber(jv)?.ToString(CultureInfo.InvariantCulture) ?? jv.ToJsonString(),
            _ => jv.ToJsonString(),
        },
        JsonArray a => string.Join(",", a.Select(ToText)),
        _ => v.ToJsonString(),
    };

    /// <summary>建立數值節點並去除多餘的尾端 0（1.50 → 1.5）。</summary>
    public static JsonValue Num(decimal d) => JsonValue.Create(d / 1.0000000000000000000000000000m);

    private static JsonValue Bool(bool b) => JsonValue.Create(b);

    private static decimal? SafeDecimal(double d)
    {
        try { return (decimal)d; } catch (OverflowException) { return null; }
    }

    private static decimal Checked(Func<decimal> f)
    {
        try { return f(); }
        catch (OverflowException) { throw new JsonLogicException("數值運算溢位。"); }
    }

    private static bool IsString(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String;

    public static bool IsNull(JsonNode? v) => v is null || (v is JsonValue jv && jv.GetValueKind() == JsonValueKind.Null);

    public static bool LooseEquals(JsonNode? a, JsonNode? b)
    {
        if (IsNull(a) || IsNull(b)) return IsNull(a) && IsNull(b);
        if (a is JsonValue && b is JsonValue)
        {
            if (IsString(a) && IsString(b)) return ToText(a) == ToText(b);
            var na = ToNumber(a); var nb = ToNumber(b);
            return na is not null && nb is not null && na.Value == nb.Value;
        }
        return JsonNode.DeepEquals(a, b);
    }

    public static bool StrictEquals(JsonNode? a, JsonNode? b)
    {
        if (IsNull(a) || IsNull(b)) return IsNull(a) && IsNull(b);
        if (a is JsonValue va && b is JsonValue vb)
        {
            var ka = va.GetValueKind(); var kb = vb.GetValueKind();
            if (ka != kb) return false;
            return ka == JsonValueKind.Number ? ToNumber(a) == ToNumber(b) : ToText(a) == ToText(b);
        }
        return JsonNode.DeepEquals(a, b);
    }

    /// <summary>比較：兩者皆為非數字字串時以序數比較（ISO 日期可正確排序），否則以數值比較；無法比較回傳 null。</summary>
    public static int? Compare(JsonNode? a, JsonNode? b)
    {
        if (IsString(a) && IsString(b))
        {
            var sa = ToText(a); var sb = ToText(b);
            if (decimal.TryParse(sa, NumberStyles.Float, CultureInfo.InvariantCulture, out var da)
                && decimal.TryParse(sb, NumberStyles.Float, CultureInfo.InvariantCulture, out var db))
                return da.CompareTo(db);
            return string.CompareOrdinal(sa, sb);
        }
        var na = ToNumber(a); var nb = ToNumber(b);
        return na is null || nb is null ? null : na.Value.CompareTo(nb.Value);
    }

    /// <summary>以點分路徑（例如 "form.items.0.qty"）取值。</summary>
    public static JsonNode? ResolveVar(JsonNode? data, JsonNode? path, out bool exists)
    {
        exists = true;
        var p = ToText(path);
        if (string.IsNullOrEmpty(p)) return data;

        JsonNode? current = data;
        foreach (var segment in p.Split('.'))
        {
            switch (current)
            {
                case JsonObject obj when obj.TryGetPropertyValue(segment, out var next):
                    current = next;
                    break;
                case JsonArray arr when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var idx)
                                        && idx < arr.Count:
                    current = arr[idx];
                    break;
                default:
                    exists = false;
                    return null;
            }
        }
        return current;
    }

    private static List<JsonNode?> Flatten(List<JsonNode?> values)
    {
        var result = new List<JsonNode?>();
        foreach (var v in values)
        {
            if (v is JsonArray arr) result.AddRange(arr);
            else result.Add(v);
        }
        return result;
    }

    private static List<JsonNode?> Pluck(JsonNode? source, string? property)
    {
        if (source is not JsonArray arr) return IsNull(source) ? [] : [source];
        if (string.IsNullOrEmpty(property)) return arr.ToList();
        return arr.Select(row => row is JsonObject o && o.TryGetPropertyValue(property, out var v) ? v : null).ToList();
    }

    private static bool TryDate(JsonNode? v, out DateTime value)
    {
        value = default;
        var s = ToText(v);
        return s.Length > 0 && DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value);
    }
}

/// <summary>SGS 修約（RFP R-07/R-08）。</summary>
public static class SgsRounding
{
    public static decimal Round(decimal value, int digits, RoundingMode mode)
    {
        digits = Math.Clamp(digits, 0, 10);
        return mode switch
        {
            RoundingMode.HalfEven => decimal.Round(value, digits, MidpointRounding.ToEven),
            RoundingMode.Ceiling => decimal.Round(value, digits, MidpointRounding.ToPositiveInfinity),
            RoundingMode.Truncate => decimal.Round(value, digits, MidpointRounding.ToZero),
            _ => decimal.Round(value, digits, MidpointRounding.AwayFromZero),
        };
    }
}
