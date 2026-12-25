using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SGS.Modules.REQ.Application.Rules;

/// <summary>
/// Canonical JSON（確定性序列化，純函式）：物件鍵以 Ordinal 排序、無空白、字串 Unicode NFC 正規化、數值去除尾端零、
/// 固定跳脫規則。相同語意的內容永遠產生相同位元組，SHA-256 指紋才能跨時間、跨機器重算比對。
/// </summary>
public static class CanonicalJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        // 固定編碼器：保留中文可讀性，且結果與執行環境無關
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        SkipValidation = false
    };

    public static string Serialize(JsonNode? node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            Write(writer, node);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>將任意 JSON 文字轉為 Canonical 形式。</summary>
    public static string Canonicalize(string json) => Serialize(JsonNode.Parse(json));

    /// <summary>SHA-256（小寫十六進位 64 字元），以 Canonical JSON 的 UTF-8 位元組計算。</summary>
    public static string Sha256(string canonicalJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson)));

    private static void Write(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var (key, value) in obj.OrderBy(p => p.Key.Normalize(NormalizationForm.FormC), StringComparer.Ordinal))
                {
                    writer.WritePropertyName(key.Normalize(NormalizationForm.FormC));
                    Write(writer, value);
                }
                writer.WriteEndObject();
                break;
            case JsonArray arr:
                writer.WriteStartArray();
                foreach (var item in arr) Write(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValue value:
                WriteValue(writer, value);
                break;
            default:
                throw new JsonException("不支援的 JSON 節點。");
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, JsonValue value)
    {
        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                writer.WriteStringValue((value.GetValue<string>() ?? string.Empty).Normalize(NormalizationForm.FormC));
                break;
            case JsonValueKind.Number:
                // 以 decimal 正規化（1.50 → 1.5、1e2 → 100）；超出 decimal 範圍的數值不允許出現在基準中
                if (!decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    throw new JsonException("基準數值超出可正規化範圍。");
                writer.WriteRawValue((d / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture), skipInputValidation: false);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new JsonException("不支援的 JSON 值。");
        }
    }
}
