using System.Globalization;
using System.Text.Json.Nodes;
using SGSFramework.DynamicForms.Schema;

namespace SGSFramework.DynamicForms.Engine;

/// <summary>
/// 預設值特殊代碼：設計者在「預設值」填入代碼，開啟新表單時由伺服器以 <see cref="TimeProvider"/> 帶入當下日期／時間。
/// <list type="bullet">
///   <item><c>@today</c>：日期（<c>yyyy-MM-dd</c>），可用於「日期」「日期時間」欄位（日期時間為當日 00:00）。</item>
///   <item><c>@now</c>：日期時間（<c>yyyy-MM-ddTHH:mm</c>），僅用於「日期時間」欄位。</item>
/// </list>
/// 時區固定為台北（UTC+8），與單號日期、匯出顯示一致。
/// 欄位同時設為唯讀時，伺服器儲存會忽略前端送來的值（見 <see cref="FormEngine.Process"/>），不可竄改。
/// </summary>
public static class DefaultValueTokens
{
    public const string Today = "@today";
    public const string Now = "@now";

    /// <summary>代碼所採用的時區位移（台北 UTC+8）。</summary>
    public static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    /// <summary>預設值是否為特殊代碼（不分大小寫，忽略前後空白）。</summary>
    public static bool TryGetToken(JsonNode? defaultValue, out string token)
    {
        token = string.Empty;
        if (defaultValue is not JsonValue v || !v.TryGetValue<string>(out var text)) return false;
        var t = text.Trim().ToLowerInvariant();
        if (t is not (Today or Now)) return false;
        token = t;
        return true;
    }

    /// <summary>該元件是否支援此代碼。</summary>
    public static bool IsSupported(FieldComponent component, string token) => component switch
    {
        FieldComponent.Date => token == Today,
        FieldComponent.DateTime => token is Today or Now,
        _ => false,
    };

    /// <summary>是否為「此欄位使用中的有效代碼」。</summary>
    public static bool IsActive(FormField field) =>
        TryGetToken(field.DefaultValue, out var token) && IsSupported(field.Component, token);

    /// <summary>
    /// 取得欄位的初始值：有效代碼依 <paramref name="now"/> 解析；
    /// 不支援的代碼不原樣寫入資料（回傳 null）；其餘為預設值的複本。
    /// </summary>
    public static JsonNode? Resolve(FormField field, DateTimeOffset now)
    {
        if (!TryGetToken(field.DefaultValue, out var token)) return field.DefaultValue?.DeepClone();
        if (!IsSupported(field.Component, token)) return null;

        var local = now.ToOffset(Offset);
        return token switch
        {
            Now => JsonValue.Create(local.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)),
            _ when field.Component == FieldComponent.DateTime =>
                JsonValue.Create(local.ToString("yyyy-MM-dd'T'00:00", CultureInfo.InvariantCulture)),
            _ => JsonValue.Create(local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        };
    }
}
