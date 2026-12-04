using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Statuses;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Results;

namespace SGSFramework.ApiInfrastructure.Controllers.V1;

/// <summary>
/// 狀態清單（系統內所有標記 [StatusEnum] 的狀態列舉：代碼、顯示名稱、說明、色調）。
/// 前端以此取得狀態標籤與下拉選項，不必各自寫死代碼與文字。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/statuses")]
[ControllerTitle("狀態清單", Icon = "fa-solid fa-list-check", Order = 91, Description = "提供系統所有狀態列舉的代碼、顯示名稱與說明")]
[RequiresPermission("SYSTEM.STATUSES.READ", "狀態清單")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class StatusesController : ApiControllerBase
{
    /// <summary>取得所有狀態類別與其成員</summary>
    [HttpGet]
    [AuthenticatedOnly]
    [Function("GetStatuses", "查詢全部狀態清單", Icon = "fa-solid fa-list-check", Order = 1, Description = "取得系統所有狀態列舉（鍵值、名稱、成員代碼 / 顯示名稱 / 說明 / 色調）")]
    [EndpointSummary("查詢全部狀態清單")]
    [EndpointDescription("回傳所有狀態類別。成員 value 即 API 傳遞的狀態代碼（列舉成員名稱），label 為繁體中文顯示名稱，tone 為 UI 色調（neutral / info / success / warning / danger）。可用 keys 以逗號分隔只取需要的類別。")]
    [ProducesResponseType(typeof(Result<IReadOnlyList<StatusEnumDto>>), StatusCodes.Status200OK)]
    public IActionResult GetAll([FromQuery] string? keys = null)
    {
        var all = StatusCatalog.GetAll();
        if (string.IsNullOrWhiteSpace(keys)) return HandleResult(Result.Success(all));

        var wanted = keys.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<StatusEnumDto> filtered = all.Where(d => wanted.Contains(d.Key)).ToList();
        return HandleResult(Result.Success(filtered));
    }

    /// <summary>以鍵值取得單一狀態類別</summary>
    [HttpGet("{key}")]
    [AuthenticatedOnly]
    [Function("GetStatusByKey", "查詢單一狀態清單", Icon = "fa-solid fa-list-check", Order = 2, Description = "以鍵值（例如 org.labAudit）取得單一狀態類別的成員")]
    [EndpointSummary("查詢單一狀態清單")]
    [ProducesResponseType(typeof(Result<StatusEnumDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult GetByKey(string key)
    {
        var dto = StatusCatalog.Find(key);
        return dto is null ? NotFound() : HandleResult(Result.Success(dto));
    }
}
