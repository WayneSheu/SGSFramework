using System.Text.Json.Nodes;
using SGS.Modules.DFM.Application.Contracts;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Application.Abstractions;

/// <summary>資料來源查詢條件。</summary>
public sealed record DataSourceQuery(
    IReadOnlyDictionary<string, string> Parameters,
    IReadOnlyList<string?> ParentValues,
    string? Search,
    DfmActor Actor);

/// <summary>
/// 動態下拉選項來源（級聯下拉）。前端只能以代碼呼叫後端登記的 provider，
/// 不允許在表單設計中填寫任意 URL（避免 SSRF 與資料外洩）。
/// 其他模組可在自己的 DI 註冊實作（介面位於本模組，故實作須與本模組一同部署）。
/// </summary>
public interface IFormDataSourceProvider
{
    /// <summary>代碼，例如 dfm.lookup。</summary>
    string Code { get; }
    string Name { get; }
    string? Description { get; }
    /// <summary>設計器可設定的固定參數名稱。</summary>
    IReadOnlyList<string> ParameterNames { get; }
    bool SupportsCascade { get; }

    Task<IReadOnlyList<FieldOption>> GetOptionsAsync(DataSourceQuery query, CancellationToken cancellationToken);
}

/// <summary>非同步函式評估上下文。</summary>
public sealed record AsyncFormFunctionContext(
    Guid FormDefinitionId,
    string FormCode,
    Guid? SubmissionId,
    JsonObject Data,
    DfmActor Actor);

/// <summary>
/// 送出時執行的伺服器端查詢函式（例如重複申請檢查、剩餘額度），結果放入評估上下文 async.{Name}，
/// 供跨欄位驗證規則以 ASYNC("name") 引用。
/// </summary>
public interface IAsyncFormFunction
{
    /// <summary>函式名稱（英數字與底線）。</summary>
    string Name { get; }
    string? Description { get; }

    Task<JsonNode?> ExecuteAsync(AsyncFormFunctionContext context, CancellationToken cancellationToken);
}
