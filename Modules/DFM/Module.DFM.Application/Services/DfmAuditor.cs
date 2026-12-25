using Microsoft.AspNetCore.Http;
using SGS.Modules.DFM.Application.Contracts;
using SGSFramework.Core.Abstractions.Logings;

namespace SGS.Modules.DFM.Application.Services;

/// <summary>DFM 操作稽核事件碼（集中管理，方便稽核人員以事件碼篩選）。事件碼不含 401／403／INVALID，避免誤觸攻擊告警。</summary>
public static class DfmAuditActions
{
    public const string Category = "DfmOperation";

    public const string VersionApprove = "DFM-VERSION-APPROVE";
    public const string VersionReject = "DFM-VERSION-REJECT";
    public const string VersionAutoPublish = "DFM-VERSION-AUTOPUBLISH";
    public const string FormEnable = "DFM-FORM-ENABLE";
    public const string FormDisable = "DFM-FORM-DISABLE";
    public const string SubmissionVoid = "DFM-SUBMISSION-VOID";
    public const string ExportPdf = "DFM-EXPORT-PDF";
    public const string ExportExcel = "DFM-EXPORT-EXCEL";
    public const string ExportBlank = "DFM-EXPORT-BLANK";
    public const string ExportReport = "DFM-EXPORT-REPORT";
    public const string ReportTemplateChange = "DFM-REPORT-TEMPLATE";
    public const string FileDownload = "DFM-FILE-DOWNLOAD";
}

/// <summary>
/// DFM「業務操作稽核」：記錄資料日誌（AuditInterceptor）看不到的行為，例如匯出、下載、核准決定、被拒絕的存取。
/// 寫入資安日誌（ISecurityLogger → LOG 模組的防篡改帳本）。訊息只放表單代碼、單號、筆數、Id，
/// <b>嚴禁放入表單欄位值</b>（避免個資再度外流到日誌）。稽核寫入失敗不影響業務流程。
/// </summary>
public interface IDfmAuditor
{
    /// <summary><paramref name="isSuccess"/> 為 false 時事件碼自動加上 -FAILED 後綴。</summary>
    void Record(string action, bool isSuccess, DfmActor actor, string messageTemplate, params object?[] args);
}

public sealed class DfmAuditor(IHttpContextAccessor? httpContextAccessor = null, ISecurityLogger? securityLogger = null) : IDfmAuditor
{
    public void Record(string action, bool isSuccess, DfmActor actor, string messageTemplate, params object?[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(actor);

        // 日誌模組未安裝的單機開發環境：不影響業務流程
        if (securityLogger is null) return;

        var clientIp = httpContextAccessor?.HttpContext?.Connection.RemoteIpAddress?.ToString();
        if (string.IsNullOrWhiteSpace(clientIp)) clientIp = "unknown";

        try
        {
            securityLogger.LogSecurity(
                isSuccess ? action : $"{action}-FAILED",
                DfmAuditActions.Category,
                actor.UserId,
                clientIp,
                "{Actor} " + messageTemplate,
                [actor.UserName, .. args]);
        }
        catch (Exception)
        {
            // 資安日誌管線本身已有落檔緩衝與自我記錄
        }
    }
}
