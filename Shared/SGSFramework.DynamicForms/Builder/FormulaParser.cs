using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SGSFramework.DynamicForms.Logic;

namespace SGSFramework.DynamicForms.Builder;

/// <summary>公式語法錯誤或引用錯誤。</summary>
public sealed class FormulaException(string message) : Exception(message);

/// <summary>公式欄位引用解析（由編譯器依目前範圍提供：頂層或某個明細子表）。</summary>
public interface IFormulaScope
{
    /// <summary>解析 {x}：回傳 JSON Logic var 路徑與相依節點。</summary>
    (string Path, string Node) ResolveScalar(string reference);
    /// <summary>解析 {table.col}：回傳陣列路徑、欄位名與相依節點。</summary>
    (string ArrayPath, string Column, string Node) ResolveColumn(string reference);
    /// <summary>解析 {table}（僅 COUNT 可用）。</summary>
    (string ArrayPath, string Node) ResolveRepeater(string reference);
}

/// <summary>公式解析結果。</summary>
public sealed record ParsedFormula(JsonNode Logic, IReadOnlySet<string> Dependencies, IReadOnlySet<string> AsyncFunctions);

/// <summary>
/// 公式文字 → JSON Logic。語法類似 Excel：
/// 運算子 <c>+ - * / % = == != &lt;&gt; &gt; &gt;= &lt; &lt;= AND OR NOT &amp;&amp; || !</c>，
/// 欄位引用 <c>{key}</c>、明細欄位 <c>{table.col}</c>，
/// 函式 SUM / AVG / MIN / MAX / COUNT / ROUND / IF / ABS / CONCAT / DATEDIFF / EMPTY / ASYNC。
/// 不使用 DataTable.Compute 或動態編譯，杜絕注入。
/// </summary>
public sealed class FormulaParser
{
    private static readonly HashSet<string> Aggregates = new(StringComparer.OrdinalIgnoreCase) { "SUM", "AVG", "MIN", "MAX", "COUNT" };

    private readonly List<Token> _tokens;
    private readonly IFormulaScope _scope;
    private readonly HashSet<string> _deps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _async = new(StringComparer.Ordinal);
    private int _pos;

    private FormulaParser(string text, IFormulaScope scope)
    {
        _tokens = Tokenize(text);
        _scope = scope;
    }

    public static ParsedFormula Parse(string text, IFormulaScope scope)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormulaException("公式不可空白。");
        if (text.Length > 2000) throw new FormulaException("公式過長（上限 2000 字元）。");
        var parser = new FormulaParser(text, scope);
        var logic = parser.ParseOr();
        if (parser.Peek().Kind != TokenKind.End)
            throw new FormulaException($"公式在「{parser.Peek().Text}」附近有多餘內容。");
        return new ParsedFormula(logic, parser._deps, parser._async);
    }

    // ---------- 遞迴下降 ----------

    private JsonNode ParseOr()
    {
        var left = ParseAnd();
        var items = new List<JsonNode> { left };
        while (Match(TokenKind.Op, "||") || MatchWord("OR")) items.Add(ParseAnd());
        return items.Count == 1 ? left : Op("or", items);
    }

    private JsonNode ParseAnd()
    {
        var left = ParseComparison();
        var items = new List<JsonNode> { left };
        while (Match(TokenKind.Op, "&&") || MatchWord("AND")) items.Add(ParseComparison());
        return items.Count == 1 ? left : Op("and", items);
    }

    private JsonNode ParseComparison()
    {
        var left = ParseAdditive();
        var t = Peek();
        if (t.Kind == TokenKind.Op && t.Text is "=" or "==" or "!=" or "<>" or ">" or ">=" or "<" or "<=")
        {
            _pos++;
            var right = ParseAdditive();
            var op = t.Text switch { "=" => "==", "<>" => "!=", _ => t.Text };
            return Op(op, [left, right]);
        }
        return left;
    }

    private JsonNode ParseAdditive()
    {
        var left = ParseMultiplicative();
        while (true)
        {
            if (Match(TokenKind.Op, "+")) left = Op("+", [left, ParseMultiplicative()]);
            else if (Match(TokenKind.Op, "-")) left = Op("-", [left, ParseMultiplicative()]);
            else return left;
        }
    }

    private JsonNode ParseMultiplicative()
    {
        var left = ParseUnary();
        while (true)
        {
            if (Match(TokenKind.Op, "*")) left = Op("*", [left, ParseUnary()]);
            else if (Match(TokenKind.Op, "/")) left = Op("/", [left, ParseUnary()]);
            else if (Match(TokenKind.Op, "%")) left = Op("%", [left, ParseUnary()]);
            else return left;
        }
    }

    private JsonNode ParseUnary()
    {
        if (Match(TokenKind.Op, "-")) return Op("-", [ParseUnary()]);
        if (Match(TokenKind.Op, "+")) return ParseUnary();
        if (Match(TokenKind.Op, "!") || MatchWord("NOT")) return Op("!", [ParseUnary()]);
        return ParsePrimary();
    }

    private JsonNode ParsePrimary()
    {
        var t = Next();
        switch (t.Kind)
        {
            case TokenKind.Number:
                return JsonLogic.Num(decimal.Parse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture));
            case TokenKind.String:
                return JsonValue.Create(t.Text);
            case TokenKind.Ref:
                {
                    if (t.Text.Contains('.'))
                        throw new FormulaException($"明細欄位 {{{t.Text}}} 只能用於 SUM / AVG / MIN / MAX / COUNT。");
                    var (path, node) = _scope.ResolveScalar(t.Text);
                    _deps.Add(node);
                    return Var(path);
                }
            case TokenKind.Paren when t.Text == "(":
                {
                    var inner = ParseOr();
                    Expect(TokenKind.Paren, ")");
                    return inner;
                }
            case TokenKind.Word:
                {
                    var word = t.Text.ToUpperInvariant();
                    switch (word)
                    {
                        case "TRUE": return JsonValue.Create(true);
                        case "FALSE": return JsonValue.Create(false);
                        case "NULL": return Op("var", [JsonValue.Create("__null__")]);
                    }
                    Expect(TokenKind.Paren, "(");
                    return ParseFunction(word);
                }
            default:
                throw new FormulaException(t.Kind == TokenKind.End ? "公式不完整。" : $"無法解析「{t.Text}」。");
        }
    }

    private JsonNode ParseFunction(string name)
    {
        // 聚合函式的單一明細引用：SUM({items.amount})、COUNT({items})
        if (Aggregates.Contains(name) && Peek().Kind == TokenKind.Ref && PeekAt(1) is { Kind: TokenKind.Paren, Text: ")" })
        {
            var reference = Next().Text;
            _pos++; // ')'
            if (reference.Contains('.'))
            {
                var (arrayPath, column, node) = _scope.ResolveColumn(reference);
                _deps.Add(node);
                var op = name switch { "SUM" => "sum", "AVG" => "avg", "MIN" => "minOf", "MAX" => "maxOf", _ => "count" };
                return Op(op, [Var(arrayPath), JsonValue.Create(column)]);
            }
            if (name == "COUNT")
            {
                var (arrayPath, node) = _scope.ResolveRepeater(reference);
                _deps.Add(node);
                return Op("count", [Var(arrayPath)]);
            }
            // 單一純量：SUM({x}) 等同 {x}
            _pos -= 2;
        }

        var args = ParseArguments();
        switch (name)
        {
            case "SUM":
                RequireArgs(name, args, 1);
                return args.Count == 1 ? Op("+", [args[0]]) : Op("+", args);
            case "AVG":
                RequireArgs(name, args, 1);
                return Op("/", [Op("+", args), JsonLogic.Num(args.Count)]);
            case "MIN":
                RequireArgs(name, args, 1);
                return Op("min", args);
            case "MAX":
                RequireArgs(name, args, 1);
                return Op("max", args);
            case "COUNT":
                RequireArgs(name, args, 1);
                return Op("count", [new JsonArray([.. args])]);
            case "ROUND":
                RequireArgs(name, args, 1, 3);
                if (args.Count == 1) args.Add(JsonLogic.Num(0));
                return Op("round", args);
            case "IF":
                RequireArgs(name, args, 2, 3);
                return Op("if", args);
            case "ABS":
                RequireArgs(name, args, 1, 1);
                return Op("abs", args);
            case "CONCAT":
                RequireArgs(name, args, 1);
                return Op("cat", args);
            case "DATEDIFF":
                RequireArgs(name, args, 2, 3);
                return Op("dateDiff", args);
            case "EMPTY":
                RequireArgs(name, args, 1, 1);
                return Op("empty", args);
            case "ASYNC":
                {
                    RequireArgs(name, args, 1, 1);
                    if (args[0] is not JsonValue v || !v.TryGetValue<string>(out var fn) || !IsIdentifier(fn))
                        throw new FormulaException("ASYNC 的參數必須是函式名稱字串，例如 ASYNC(\"duplicateCheck\")。");
                    _async.Add(fn);
                    return Var($"async.{fn}");
                }
            default:
                throw new FormulaException($"不支援的函式：{name}");
        }
    }

    private List<JsonNode> ParseArguments()
    {
        var args = new List<JsonNode>();
        if (Match(TokenKind.Paren, ")")) return args;
        do { args.Add(ParseOr()); } while (Match(TokenKind.Comma, ","));
        Expect(TokenKind.Paren, ")");
        return args;
    }

    private static void RequireArgs(string name, List<JsonNode> args, int min, int max = int.MaxValue)
    {
        if (args.Count < min || args.Count > max)
            throw new FormulaException(max == int.MaxValue
                ? $"{name} 至少需要 {min} 個參數。"
                : $"{name} 需要 {min}~{max} 個參數。");
    }

    private static JsonObject Op(string op, IEnumerable<JsonNode> args) => new() { [op] = new JsonArray([.. args]) };
    private static JsonObject Var(string path) => new() { ["var"] = path };

    internal static bool IsIdentifier(string s) =>
        s.Length is > 0 and <= 64 && char.IsAsciiLetter(s[0]) && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    // ---------- Token ----------

    private enum TokenKind { Number, String, Ref, Word, Op, Paren, Comma, End }

    private readonly record struct Token(TokenKind Kind, string Text);

    private Token Peek() => _tokens[_pos];
    private Token PeekAt(int offset) => _pos + offset < _tokens.Count ? _tokens[_pos + offset] : _tokens[^1];
    private Token Next() => _tokens[_pos < _tokens.Count - 1 ? _pos++ : _pos];

    private bool Match(TokenKind kind, string text)
    {
        var t = Peek();
        if (t.Kind == kind && t.Text == text) { _pos++; return true; }
        return false;
    }

    private bool MatchWord(string word)
    {
        var t = Peek();
        // 只有後面不是 "(" 時才當成邏輯運算子
        if (t.Kind == TokenKind.Word && string.Equals(t.Text, word, StringComparison.OrdinalIgnoreCase)
            && PeekAt(1) is not { Kind: TokenKind.Paren, Text: "(" })
        {
            _pos++;
            return true;
        }
        return false;
    }

    private void Expect(TokenKind kind, string text)
    {
        if (!Match(kind, text)) throw new FormulaException($"預期「{text}」，但遇到「{Peek().Text}」。");
    }

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1])))
            {
                int start = i;
                while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.')) i++;
                var num = s[start..i];
                if (!decimal.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    throw new FormulaException($"數字格式錯誤：{num}");
                tokens.Add(new(TokenKind.Number, num));
                continue;
            }

            if (c is '"' or '\'')
            {
                var sb = new StringBuilder();
                i++;
                while (i < s.Length && s[i] != c)
                {
                    if (s[i] == '\\' && i + 1 < s.Length) i++;
                    sb.Append(s[i++]);
                }
                if (i >= s.Length) throw new FormulaException("字串缺少結尾引號。");
                i++;
                tokens.Add(new(TokenKind.String, sb.ToString()));
                continue;
            }

            if (c == '{')
            {
                var end = s.IndexOf('}', i);
                if (end < 0) throw new FormulaException("欄位引用缺少「}」。");
                var reference = s[(i + 1)..end].Trim();
                if (reference.Length == 0) throw new FormulaException("欄位引用不可空白。");
                tokens.Add(new(TokenKind.Ref, reference));
                i = end + 1;
                continue;
            }

            if (char.IsAsciiLetter(c))
            {
                int start = i;
                while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) i++;
                tokens.Add(new(TokenKind.Word, s[start..i]));
                continue;
            }

            if (c is '(' or ')') { tokens.Add(new(TokenKind.Paren, c.ToString())); i++; continue; }
            if (c == ',') { tokens.Add(new(TokenKind.Comma, ",")); i++; continue; }

            var two = i + 1 < s.Length ? s.Substring(i, 2) : string.Empty;
            if (two is "==" or "!=" or "<>" or ">=" or "<=" or "&&" or "||")
            {
                tokens.Add(new(TokenKind.Op, two));
                i += 2;
                continue;
            }
            if (c is '+' or '-' or '*' or '/' or '%' or '=' or '>' or '<' or '!')
            {
                tokens.Add(new(TokenKind.Op, c.ToString()));
                i++;
                continue;
            }
            throw new FormulaException($"無法辨識的字元：{c}");
        }
        tokens.Add(new(TokenKind.End, "結尾"));
        return tokens;
    }
}
