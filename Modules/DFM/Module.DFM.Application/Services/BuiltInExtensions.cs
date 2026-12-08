using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.DFM.Application.Abstractions;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Infrastructure.Dbcontexts;
using SGS.Modules.DFM.Infrastructure.Entities;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Services;

// 內建的擴充點實作：除了提供常用功能，也是 IFormDataSourceProvider / IAsyncFormFunction 的參考寫法。
// 擴充點的共通原則：只讀取後端自己的資料、參數由登錄的代碼決定（設計器不得填任意 URL）、不依賴使用者輸入組 SQL。

/// <summary>
/// 內建資料來源 <c>dfm.forms</c>：列出「已發佈且啟用」的動態表單，選項值為表單代碼、標籤為表單名稱。
/// 用途：在一張表單中選擇另一張表單（例如「變更申請」關聯到原申請表單）。
/// 只列出目前使用者可填寫的表單（表單設定了可填寫角色時，須具其中一個角色）；
/// 參數 <c>category</c>（選填）限制分類代碼。
/// </summary>
public sealed class PublishedFormsDataSourceProvider(DFMDbContext db) : IFormDataSourceProvider
{
    public const string ProviderCode = "dfm.forms";
    public const string CategoryParameter = "category";

    public string Code => ProviderCode;
    public string Name => "已發佈表單";
    public string? Description => "列出已發佈且啟用、且目前使用者可填寫的動態表單（值為表單代碼）；可用參數 category 限制分類。";
    public IReadOnlyList<string> ParameterNames { get; } = [CategoryParameter];
    public bool SupportsCascade => false;

    public async Task<IReadOnlyList<FieldOption>> GetOptionsAsync(DataSourceQuery query, CancellationToken cancellationToken)
    {
        var forms = db.FormDefinitions.AsNoTracking().Where(f => f.IsEnabled && f.PublishedVersionId != null);

        if (query.Parameters.TryGetValue(CategoryParameter, out var category) && !string.IsNullOrWhiteSpace(category))
        {
            forms = forms.Where(f => f.CategoryCode == category);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            forms = forms.Where(f => f.Code.Contains(query.Search) || f.Name.Contains(query.Search));
        }

        var rows = await forms.OrderBy(f => f.Name).ThenBy(f => f.Code)
            .Take(1000)
            .Select(f => new { f.Code, f.Name, f.AllowedRoles })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // 可填寫角色以逗號分隔存放，於記憶體比對（表單數量有限）
        return rows
            .Where(f => CanFill(f.AllowedRoles, query.Actor))
            .Select(f => new FieldOption { Value = f.Code, Label = f.Name })
            .ToList();
    }

    private static bool CanFill(string? allowedRoles, DfmActor actor)
    {
        if (string.IsNullOrWhiteSpace(allowedRoles)) return true;
        return allowedRoles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(actor.Roles.Contains);
    }
}

/// <summary>
/// 內建非同步函式 <c>my_submissions_total</c>：目前使用者「已送出」本表單的累計筆數（不含作廢與草稿）。
/// 用途：每人限填一次，驗證規則寫 <c>ASYNC("my_submissions_total") &gt; 0</c> 並設定錯誤訊息「您已填寫過此表單」。
/// </summary>
public sealed class MySubmissionsTotalFunction(DFMDbContext db) : IAsyncFormFunction
{
    public const string FunctionName = "my_submissions_total";

    public string Name => FunctionName;
    public string? Description => "目前使用者已送出本表單的累計筆數（不含草稿與已作廢）；可用於每人限填一次。";

    public async Task<JsonNode?> ExecuteAsync(AsyncFormFunctionContext context, CancellationToken cancellationToken)
    {
        var count = await db.Submissions.AsNoTracking()
            .CountAsync(s => s.FormDefinitionId == context.FormDefinitionId
                             && s.OwnerId == context.Actor.UserId
                             && s.Status == SubmissionStatus.Submitted
                             && s.Id != context.SubmissionId, cancellationToken).ConfigureAwait(false);
        return JsonValue.Create(count);
    }
}

/// <summary>
/// 內建非同步函式 <c>my_submissions_today</c>：目前使用者「今天」（台北時間）已送出本表單的筆數。
/// 用途：每日限填次數，例如 <c>ASYNC("my_submissions_today") &gt;= 3</c> 時報錯「今日已達填寫上限」。
/// </summary>
public sealed class MySubmissionsTodayFunction(DFMDbContext db, TimeProvider clock) : IAsyncFormFunction
{
    public const string FunctionName = "my_submissions_today";

    /// <summary>與 @today / @now 預設值代碼一致，固定台北時間（UTC+8）。</summary>
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    public string Name => FunctionName;
    public string? Description => "目前使用者今天（台北時間）已送出本表單的筆數；可用於每日限填次數。";

    public async Task<JsonNode?> ExecuteAsync(AsyncFormFunctionContext context, CancellationToken cancellationToken)
    {
        var local = clock.GetUtcNow().ToOffset(Taipei);
        var startOfDay = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, Taipei).ToUniversalTime();

        var count = await db.Submissions.AsNoTracking()
            .CountAsync(s => s.FormDefinitionId == context.FormDefinitionId
                             && s.OwnerId == context.Actor.UserId
                             && s.Status == SubmissionStatus.Submitted
                             && s.SubmittedAtUtc >= startOfDay
                             && s.Id != context.SubmissionId, cancellationToken).ConfigureAwait(false);
        return JsonValue.Create(count);
    }
}
