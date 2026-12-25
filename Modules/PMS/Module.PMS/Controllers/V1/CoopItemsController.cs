using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.PMS.Application.Contracts;
using SGS.Modules.PMS.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.Paginations;

namespace SGS.Modules.PMS.Controllers.V1;

/// <summary>
/// 甲方協力事項管理（跨合約總覽）：集中追蹤我參與合約的協力事項（逾期、通知期限、負責人與甲方窗口），並可批次標記完成。
/// 只列我是成員的合約；單筆新增、修改、免除、通知書仍在各合約的「履約管理」頁籤進行（權限與規則相同）。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/pms/coop-items")]
[ControllerTitle("甲方協力事項", Icon = "fa-solid fa-handshake", Order = 44, Description = "跨合約追蹤甲方協力事項")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class CoopItemsController(ContractFulfillmentService fulfillment) : PmsControllerBase
{
    /// <summary>跨合約查詢甲方協力事項（燈號、狀態、類型、到期區間、關鍵字）</summary>
    [HttpPost("search")]
    [Function("SearchCoopItems", "甲方協力事項", Icon = "fa-solid fa-handshake", Order = 1, Description = "跨合約查詢甲方協力事項與逾期燈號", IsMenu = true, Path = "/sgs.modules.pms/coop-items")]
    [RequiresPermission("PMS.COOP.READ", "檢視甲方協力事項")]
    [ProducesResponseType(typeof(PagedResult<CoopItemRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<CoopItemRowDto>>> Search([FromBody] CoopSearchRequest request, CancellationToken ct = default) =>
        Ok(await fulfillment.SearchCoopItemsAsync(CurrentUserId, request ?? new CoopSearchRequest(), ct).ConfigureAwait(false));

    // 匯出端點刻意不加 [Function]：與選單入口共用 PMS.COOP.READ，登記為功能會讓選單同步把選單節點改綁到這個非選單功能而隱藏。
    /// <summary>依目前篩選條件匯出甲方協力事項總表（Excel，不分頁）</summary>
    [HttpPost("export")]
    [RequiresPermission("PMS.COOP.READ", "檢視甲方協力事項")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> Export([FromBody] CoopSearchRequest request, CancellationToken ct = default)
    {
        var result = await fulfillment.ExportCoopItemsAsync(CurrentUserId, Actor, request ?? new CoopSearchRequest(), ct).ConfigureAwait(false);
        if (result.Error is not null) return ProblemFrom(result.Error);

        Response.Headers.CacheControl = "private, no-store";
        ApplySecurityHeaders();
        return File(result.Value!.Content, result.Value.ContentType, result.Value.FileName);
    }

    /// <summary>批次標記完成（逐筆套用單筆規則；單筆失敗不影響其他筆）</summary>
    [HttpPost("batch-complete")]
    [Function("BatchCompleteCoopItems", "批次完成甲方協力事項", Order = 2, Description = "一次記錄多項協力事項的甲方完成日")]
    [RequiresPermission("PMS.COOP.MANAGE", "維護甲方協力事項", ActionCategory.Operational)]
    [ProducesResponseType(typeof(CoopBatchResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<CoopBatchResult>> BatchComplete([FromBody] CoopBatchCompleteRequest request, CancellationToken ct = default) =>
        Ok(await fulfillment.BatchCompleteCoopItemsAsync(CurrentUserId, Actor, request, ct).ConfigureAwait(false));
}
