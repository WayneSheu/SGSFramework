using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGS.Modules.ORG.Application.Reports.Dtos;
using SGS.Modules.ORG.Application.Reports.Generators;
using SGS.Modules.ORG.Application.Services;
using SGSFramework.AuthTokenBucket.Attributes;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.ReportCategories;
using SGSFramework.Core.Abstractions.ReportAccess;
using SGSFramework.ReportEngine.Abstractions;
using SGSFramework.ReportEngine.Controllers.Base;
using SGSFramework.ReportEngine.Security;
using System.Net.Mime;

namespace SGS.Modules.ORG.Controllers.V1;

/// <summary>
/// ME實驗室報表控制器範例，說明 RequireLaboratory(RuleKey) 與 RequireReportCategory(ReportActions.View, RuleKey) 的使用方式：
/// 實驗室類別（ME）與報告類別（ENV、ISO14064、CARBON）都由動態規則決定，可在規則管理維護。
/// 提供報表數據查詢、快取與 PDF 下載服務。
/// </summary>
[ApiController]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/reports/laboratories")]
[ControllerTitle("ME實驗室報表管理", Icon = "fa-solid fa-flask", Order = 10, Description = "提供ME實驗室相關報表數據準備、分類查詢與 PDF 下載服務。")]
[RequiresPermission("ORG.MELABORATORYREPORT.READ")]
[RequireLaboratory(RuleKey = "ORG.MELABORATORYREPORT")]
[Produces(MediaTypeNames.Application.Json)]
[Consumes(MediaTypeNames.Application.Json)]
public class MELaboratoryReportController : ReportDownloadControllerBase<LaboratoryListReportDto>
{
    private readonly ILogger<MELaboratoryReportController> _logger;
    private readonly ILaboratoryQueryService _laboratoryQueryService;
    private readonly IReportAccessAuthorizationService _reportAccessService;
    private const string ReportTypeCode = "RPT_LAB_LIST";
    private const string SingleReportTypeCode = "RPT_ME_REPORT";

    public MELaboratoryReportController(
        ILogger<MELaboratoryReportController> logger,
        IReportAuthorizationService authorizationService,
        ILaboratoryQueryService laboratoryQueryService,
        IReportAccessAuthorizationService reportAccessService,
        IReportCacheService cacheService)
        : base(authorizationService, cacheService)
    {
        _reportAccessService = reportAccessService ?? throw new ArgumentNullException(nameof(reportAccessService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _laboratoryQueryService = laboratoryQueryService ?? throw new ArgumentNullException(nameof(laboratoryQueryService));
    }

    /// <summary>
    /// 查詢實驗室清單（範例資料；篩選條件與 PDF 下載一致）
    /// </summary>
    /// <param name="request">報表查詢篩選條件</param>
    /// <param name="cancellationToken">取消權牌</param>
    [HttpPost("search")]
    [Function("SearchMELaboratories", "查詢ME實驗室清單", Icon = "fa-solid fa-magnifying-glass", Order = 4, Description = "依關鍵字、類別、狀態查詢 ME 實驗室範例清單")]
    [RequiresPermission("ORG.MELABORATORYREPORT.READ")]
    [EndpointSummary("查詢ME實驗室清單")]
    [EndpointDescription("依關鍵字、類別、狀態查詢 ME 實驗室範例清單（範例資料）。")]
    [ProducesResponseType(typeof(IReadOnlyList<LaboratoryItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<LaboratoryItemDto>>> SearchLaboratories([FromBody] LaboratoryQueryRequest request, CancellationToken cancellationToken = default) =>
        Ok(await _laboratoryQueryService.SearchLaboratoriesAsync(request ?? new LaboratoryQueryRequest(), cancellationToken));

    /// <summary>
    /// 產生快取 Key 的查詢
    /// </summary>
    /// <param name="request">報表查詢篩選條件</param>
    [HttpPost("prepare-cache")]
    [Function("PrepareReportCache", "準備報表快取資料", Icon = "fa-solid fa-database", Order = 1, Description = "預先查詢實驗室報表數據並寫入快取，回傳快取識別碼以供後續下載使用")]
    [RequiresPermission("ORG.MELABORATORYREPORT.DOWNLOAD", "下載報表")]
    [EndpointSummary("準備報表快取資料")]
    [EndpointDescription("預先查詢實驗室報表數據並寫入快取，回傳快取識別碼以供後續下載使用。")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> PrepareReportCache([FromBody] LaboratoryQueryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 僅採信 DynamicRuleAuthorizationFilter 驗證後寫入的實驗室上下文，或已簽署 JWT Claims，嚴禁信任用戶端 Header
        string targetLabId = HttpContext.Items["TenantLabId"]?.ToString()
                          ?? (User.Identity?.IsAuthenticated == true
                              ? User.FindFirst("TenantLabId")?.Value ?? User.FindFirst("tenant_id")?.Value
                              : null)
                          ?? string.Empty;

        if (string.IsNullOrWhiteSpace(targetLabId))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求數據",
                Detail = "缺少必要的實驗室上下文範圍 (TargetLabId)。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            var reportData = await _laboratoryQueryService.GetReportDataAsync(User.Identity?.Name ?? "System", targetLabId, request);
            string cacheKey = await _cacheService.PrepareAndCacheReportAsync(reportData);

            return Ok(new { cacheKey });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "準備實驗室報表快取資料時發生非預期錯誤。TargetLabId: {TargetLabId}", targetLabId);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "無法產生報表快取資料。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 取得特定報表類別之清單資料
    /// </summary>
    /// <param name="categoryCode">報表類別代碼</param>
    /// <param name="cancellationToken">取消權牌</param>
    [HttpGet("category/{categoryCode}")]
    [Function("GetReportsByCategory", "ME實驗室報表", Icon = "fa-solid fa-folder-open", Order = 2, Description = "透過動態規則引擎驗證報表類別權限後取得清單", IsMenu = true, Path = "/sgs.modules.org/melaboratoryreport")]
    [RequireReportCategory(ReportActions.View, RuleKey = "ORG.MELABORATORYREPORT.CATEGORY")]
    [RequiresPermission("ORG.MELABORATORYREPORT.READ")]
    [EndpointSummary("取得指定報表類別清單")]
    [EndpointDescription("透過動態規則引擎驗證報表類別權限後取得清單。")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetReportsByCategoryAsync([FromRoute] string categoryCode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryCode);

        try
        {
            // 範例資料：通過兩條動態規則（實驗室類別、報告類別）後，回傳該類別的範例報告
            var items = await _laboratoryQueryService.GetReportsByCategoryAsync(categoryCode, cancellationToken);
            return Ok(new { success = true, category = categoryCode, message = "成功通過報表類別動態規則引擎驗證。", total = items.Count, items });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "取得報表類別清單時發生非預期錯誤，類別: {CategoryCode}", categoryCode);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = $"無法取得報表類別資料 (Category: {categoryCode})。",
                Instance = HttpContext.Request.Path
            });
        }
    }

    /// <summary>
    /// 下載單份報告 PDF（範例資料）：除端點層的兩條動態規則外，再逐筆檢查該報告的類別授權，且僅已發行的報告可下載。
    /// </summary>
    /// <param name="reportNo">報告編號</param>
    /// <param name="cancellationToken">取消權牌</param>
    [HttpGet("reports/{reportNo}/download")]
    [Function("DownloadMEReport", "下載ME實驗室報告", Icon = "fa-solid fa-file-arrow-down", Order = 5, Description = "下載單份報告 PDF（逐筆檢查報告類別授權，僅已發行報告可下載）")]
    [RequireReportCategory(ReportActions.View, RuleKey = "ORG.MELABORATORYREPORT.CATEGORY")]
    [RequiresPermission("ORG.MELABORATORYREPORT.DOWNLOAD", "下載報表")]
    [EndpointSummary("下載ME實驗室報告")]
    [EndpointDescription("下載單份報告 PDF（範例資料）。逐筆檢查報告類別授權，僅已發行報告可下載，並寫入下載稽核。")]
    [Produces("application/pdf", "application/json")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DownloadReportAsync([FromRoute] string reportNo, CancellationToken cancellationToken = default)
    {
        var report = await _laboratoryQueryService.GetReportAsync(reportNo, cancellationToken);
        if (report is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "資源不存在",
                Detail = $"找不到報告 {reportNo}。",
                Instance = HttpContext.Request.Path
            });
        }

        // 逐筆授權：端點規則只確認「具備任一允許類別的授權」，這裡再確認「這份報告的類別」也在授權內（防止跨類別下載）
        Guid.TryParse(HttpContext.Items["TenantLabId"]?.ToString(), out var tenantLabId);
        var allowed = tenantLabId != Guid.Empty &&
                      await _reportAccessService.HasCategoryActionAsync(User, tenantLabId, [report.CategoryCode], ReportActions.View, cancellationToken);
        if (!allowed)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Forbidden",
                Detail = $"您對報告類別 {report.CategoryCode} 沒有目前實驗室的檢視授權，或該實驗室未承作此類別。",
                Instance = HttpContext.Request.Path
            });
        }

        if (!string.Equals(report.Status, "Published", StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "報告尚未發行",
                Detail = $"報告 {report.ReportNo} 目前為「{MeReportPdfGenerator.StatusText(report.Status)}」，僅已發行的報告可下載。",
                Instance = HttpContext.Request.Path
            });
        }

        var timeProvider = HttpContext.RequestServices.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System;
        var pdf = MeReportPdfGenerator.Generate(report, User.Identity?.Name ?? "System", timeProvider.GetLocalNow().ToString("yyyy-MM-dd HH:mm"));

        var accessLogger = HttpContext.RequestServices.GetService(typeof(IReportAccessLogger)) as IReportAccessLogger ?? NullReportAccessLogger.Instance;
        await accessLogger.LogAsync(User, SingleReportTypeCode, report.ReportNo, ReportAccessAction.Download, cancellationToken);

        return File(pdf, "application/pdf", $"{report.ReportNo}.pdf");
    }

    /// <summary>
    /// 下載實驗室列表 PDF 報表
    /// </summary>
    /// <param name="cacheKey">快取識別碼 (前端先行呼叫查詢 API 將資料寫入快取後取得)</param>
    [HttpGet("download")]
    [Function("DownloadLaboratoryListReport", "下載實驗室列表報表", Icon = "fa-solid fa-file-pdf", Order = 3, Description = "依據快取金鑰產生並下載 PDF 格式之實驗室清單報表")]
    [RequiresPermission("ORG.MELABORATORYREPORT.DOWNLOAD", "下載報表")]
    [EndpointSummary("下載實驗室列表報表")]
    [EndpointDescription("依據快取金鑰產生並下載 PDF 格式之實驗室清單報表。")]
    [Produces("application/pdf", "application/json")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> DownloadLaboratoryListReport([FromQuery] string cacheKey)
    {
        if (string.IsNullOrWhiteSpace(cacheKey))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "無效的請求參數",
                Detail = "快取識別碼 (cacheKey) 不可為空。",
                Instance = HttpContext.Request.Path
            });
        }

        try
        {
            return await ExecuteDownloadPdfAsync(
                reportTypeCode: ReportTypeCode,
                cacheKey: cacheKey,
                fileDownloadName: "Laboratory_List_Report",
                reportGenerator: reportData =>
                {
                    var generator = new LaboratoryListReportGenerator(reportData.Details);
                    generator.SetReportData(reportData);
                    return generator.GeneratePdf();
                }
            );
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogWarning(ex, "下載實驗室報表失敗：找不到對應的快取資料。CacheKey: {CacheKey}", cacheKey);
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "資源不存在",
                Detail = "報表快取資料已過期或不存在，請重新進行查詢。",
                Instance = HttpContext.Request.Path
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "下載實驗室列表報表時發生非預期錯誤。CacheKey: {CacheKey}", cacheKey);
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "伺服器內部錯誤",
                Detail = "產生並下載報表檔案時發生錯誤。",
                Instance = HttpContext.Request.Path
            });
        }
    }
}