using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>選單清單維護（內建資料來源 dfm.lookup 的內容，可設上層值做級聯）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/lookups")]
[ControllerTitle("選單清單", Icon = "fa-solid fa-list-ul", Order = 5, Description = "動態表單下拉選單清單維護")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class LookupsController(LookupService lookups) : DfmControllerBase
{
    /// <summary>列出所有清單代碼</summary>
    [HttpGet]
    [Function("DfmListLookups", "選單清單", Icon = "fa-solid fa-list-ul", Order = 5, Description = "維護下拉選單清單", IsMenu = true, Path = "/sgs.modules.dfm/lookups")]
    [RequiresPermission(LookupManage, "維護動態表單選單清單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(IReadOnlyList<LookupListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<LookupListDto>>> Lists(CancellationToken ct = default) =>
        Ok(await lookups.ListListsAsync(ct).ConfigureAwait(false));

    /// <summary>列出清單項目</summary>
    [HttpGet("{listCode}/items")]
    [Function("DfmListLookupItems", "清單項目", Order = 1, Description = "列出清單項目")]
    [RequiresPermission(LookupManage, "維護動態表單選單清單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(IReadOnlyList<LookupItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<LookupItemDto>>> Items(string listCode, CancellationToken ct = default) =>
        Ok(await lookups.ListItemsAsync(listCode, ct).ConfigureAwait(false));

    /// <summary>新增清單項目</summary>
    [HttpPost("items")]
    [Function("DfmCreateLookupItem", "新增清單項目", Order = 2, Description = "新增清單項目")]
    [RequiresPermission(LookupManage, "維護動態表單選單清單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(LookupItemDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<LookupItemDto>> Create([FromBody] LookupItemInput input, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await lookups.SaveAsync(null, input, actor, ct).ConfigureAwait(false));
    }

    /// <summary>修改清單項目</summary>
    [HttpPut("items/{id:guid}")]
    [Function("DfmUpdateLookupItem", "修改清單項目", Order = 3, Description = "修改清單項目")]
    [RequiresPermission(LookupManage, "維護動態表單選單清單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(LookupItemDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<LookupItemDto>> Update(Guid id, [FromBody] LookupItemInput input, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await lookups.SaveAsync(id, input, actor, ct).ConfigureAwait(false));
    }

    /// <summary>刪除清單項目（已填寫紀錄保留 _label 快照，不受影響）</summary>
    [HttpDelete("items/{id:guid}")]
    [Function("DfmDeleteLookupItem", "刪除清單項目", Order = 4, Description = "刪除清單項目")]
    [RequiresPermission(LookupManage, "維護動態表單選單清單", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Delete(Guid id, CancellationToken ct = default) =>
        NoContentFrom(await lookups.DeleteAsync(id, ct).ConfigureAwait(false));
}
