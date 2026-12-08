using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SGSFramework.DynamicForms.Builder;
using SGSFramework.DynamicForms.Schema;

namespace SGSFramework.DynamicForms;

/// <summary>BuilderJson / SchemaJson 的統一序列化設定（camelCase、省略 null、列舉以字串表示）。</summary>
public static class DynamicFormJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 64,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static FormSchema DeserializeSchema(string json) =>
        Deserialize<FormSchema>(json) ?? throw new JsonException("SchemaJson 內容為空。");

    public static FormBuilderModel DeserializeBuilder(string json) =>
        Deserialize<FormBuilderModel>(json) ?? throw new JsonException("BuilderJson 內容為空。");
}
