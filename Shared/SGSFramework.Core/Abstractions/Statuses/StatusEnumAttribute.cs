namespace SGSFramework.Core.Abstractions.Statuses;

/// <summary>
/// 標記「狀態列舉」：標記後會自動出現在狀態清單 API（GET api/v1/statuses），
/// 前端不必各自維護狀態代碼與顯示名稱。
/// 成員顯示名稱 / 說明沿用 <c>[Display(Name, Description)]</c>；UI 色調以 <see cref="StatusToneAttribute"/> 標記。
/// 外掛模組（獨立 AssemblyLoadContext）內的列舉亦以名稱比對，不需任何額外註冊。
/// </summary>
/// <remarks>
/// 新增的狀態列舉建議同時標記 <c>[JsonConverter(typeof(JsonStringEnumConverter))]</c>，讓 API 以成員名稱字串傳遞；
/// 既有列舉若為相容性仍以數值傳遞，狀態清單同時提供 value（名稱）與 number（數值），前端依該欄位實際型別擇一比對。
/// 資料庫若需以字串儲存請於 EF 設定 <c>HasConversion&lt;string&gt;()</c>。
/// </remarks>
[AttributeUsage(AttributeTargets.Enum, AllowMultiple = false, Inherited = false)]
public sealed class StatusEnumAttribute : Attribute
{
    /// <summary>目錄鍵值（全域唯一，建議「模組.名稱」，例如 org.labAudit）</summary>
    public string Key { get; }

    /// <summary>狀態類別的顯示名稱（例如「稽核指派狀態」）</summary>
    public string Title { get; }

    /// <summary>補充說明（例如狀態由誰計算、轉換規則）</summary>
    public string? Description { get; init; }

    public StatusEnumAttribute(string key, string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Key = key;
        Title = title;
    }
}

/// <summary>狀態成員的 UI 色調（供前端標籤配色，不含任何樣式實作細節）</summary>
public static class StatusTones
{
    public const string Neutral = "neutral";
    public const string Info = "info";
    public const string Success = "success";
    public const string Warning = "warning";
    public const string Danger = "danger";
}

/// <summary>標記狀態成員的 UI 色調，見 <see cref="StatusTones"/>；未標記視為 neutral</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
public sealed class StatusToneAttribute : Attribute
{
    public string Tone { get; }

    public StatusToneAttribute(string tone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tone);
        Tone = tone;
    }
}
