using System.Security.Claims;
using SGSFramework.ReportEngine.Security;

namespace SGS.Modules.ORG.Application.Reports.Security
{
    /// <summary>
    /// ORG 報表（ME 實驗室報表範例）的報表層授權：只要求「已通過驗證」。
    /// 功能層權限由控制器動作上的 <c>[RequiresPermission]</c>（ORG.MELABORATORYREPORT.READ／DOWNLOAD）負責，
    /// 實驗室類別與報告類別由動態規則負責；框架預設的 <see cref="ReportAuthorizationService"/> 是比對名為
    /// <c>Permission</c> 的 Claim（值為報表代碼），本系統的權杖不是這種格式，沿用會使下載一律被拒絕。
    /// 其他模組可註冊自己的實作覆蓋（此處使用 TryAdd）。
    /// </summary>
    public sealed class AuthenticatedReportAuthorizationService : IReportAuthorizationService
    {
        public Task<bool> AuthorizeAsync(ClaimsPrincipal user, string reportTypeCode) =>
            Task.FromResult(user?.Identity?.IsAuthenticated == true);
    }
}
