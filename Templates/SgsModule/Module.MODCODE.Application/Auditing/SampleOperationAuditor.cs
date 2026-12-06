using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using SGSFramework.Core.Abstractions.Logings;

namespace SGS.Modules.MODCODE.Application.Auditing;

/// <summary>
/// 範例模組「業務操作稽核」：記錄誰在何時對哪個範例 / 附件做了什麼動作，成功與失敗都留下軌跡。
/// 與「資料日誌」互補：資料日誌由 AuditInterceptor 自動記錄資料列的新舊值（只記成功寫入的變更）；
/// 操作稽核則主動記錄資料日誌看不到的行為，例如下載附件、被拒絕的上傳、失敗的刪除。
/// 寫入資安日誌（ISecurityLogger → SGS.Modules.LOG 的防篡改帳本），訊息中不得放入檔案內容等敏感資料。
/// </summary>
public interface ISampleOperationAuditor
{
    /// <summary>記錄一筆操作稽核。<paramref name="isSuccess"/> 為 false 時事件碼自動加上 -FAILED 後綴。</summary>
    void Record(string action, bool isSuccess, int sampleId, Guid? attachmentId = null, string? detail = null);
}

/// <summary>操作稽核事件碼（集中管理，方便稽核人員以事件碼篩選）。</summary>
public static class SampleAuditActions
{
    public const string SampleDelete = "EXM-SAMPLE-DELETE";
    public const string AttachmentUpload = "EXM-ATTACHMENT-UPLOAD";
    public const string AttachmentDownload = "EXM-ATTACHMENT-DOWNLOAD";
    public const string AttachmentDelete = "EXM-ATTACHMENT-DELETE";

    /// <summary>資安日誌的事件分類</summary>
    public const string Category = "ExampleOperation";
}

public sealed class SampleOperationAuditor(
    IHttpContextAccessor httpContextAccessor,
    ISecurityLogger? securityLogger = null) : ISampleOperationAuditor
{
    public void Record(string action, bool isSuccess, int sampleId, Guid? attachmentId = null, string? detail = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        // 稽核服務未註冊（如日誌模組未安裝的單機開發環境）：不影響業務流程
        if (securityLogger is null) return;

        var http = httpContextAccessor.HttpContext;
        var userId = http?.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var clientIp = http?.Connection.RemoteIpAddress?.ToString();
        if (string.IsNullOrWhiteSpace(clientIp)) clientIp = "unknown";

        // 事件碼不含 401/403/INVALID 等字樣，避免被誤判為需告警的攻擊事件
        var eventCode = isSuccess ? action : $"{action}-FAILED";

        try
        {
            securityLogger.LogSecurity(
                eventCode,
                SampleAuditActions.Category,
                userId,
                clientIp,
                "範例操作 {Action} 結果 {Result}：範例 {SampleId} 附件 {AttachmentId} {Detail}",
                action, isSuccess ? "成功" : "失敗", sampleId, attachmentId, detail);
        }
        catch (Exception)
        {
            // 稽核寫入失敗不可讓使用者操作失敗；資安日誌管線本身已有落檔緩衝與自我記錄
        }
    }
}
