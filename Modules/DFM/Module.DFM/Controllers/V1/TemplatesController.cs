using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>表單範本（快速建置）：可由既有版本另存為範本，建立表單時選用。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/templates")]
[ControllerTitle("表單範本", Icon = "fa-solid fa-clone", Order = 6, Description = "動態表單範本維護")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class TemplatesController(FormCatalogService catalog) : DfmControllerBase
{
    /// <summary>列出範本</summary>
    [HttpGet]
    [Function("DfmListTemplates", "表單範本", Icon = "fa-solid fa-clone", Order = 6, Description = "維護表單範本", IsMenu = true, Path = "/sgs.modules.dfm/templates")]
    [RequiresPermission(TemplateManage, "維護動態表單範本", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(IReadOnlyList<TemplateSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TemplateSummaryDto>>> List([FromQuery] bool includeDisabled = false, CancellationToken ct = default) =>
        Ok(await catalog.ListTemplatesAsync(includeDisabled, ct).ConfigureAwait(false));

    /// <summary>取得範本</summary>
    [HttpGet("{id:guid}")]
    [Function("DfmGetTemplate", "檢視範本", Order = 1, Description = "取得範本內容")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(TemplateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TemplateDto>> Get(Guid id, CancellationToken ct = default) =>
        FromResult(await catalog.GetTemplateAsync(id, ct).ConfigureAwait(false));

    /// <summary>新增範本</summary>
    [HttpPost]
    [Function("DfmCreateTemplate", "新增範本", Order = 2, Description = "新增表單範本")]
    [RequiresPermission(TemplateManage, "維護動態表單範本", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(TemplateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TemplateDto>> Create([FromBody] TemplateInput input, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.SaveTemplateAsync(null, input, actor, ct).ConfigureAwait(false));
    }

    /// <summary>由表單版本另存為範本</summary>
    [HttpPost("from-version")]
    [Function("DfmCreateTemplateFromVersion", "另存為範本", Order = 3, Description = "由表單版本建立範本")]
    [RequiresPermission(TemplateManage, "維護動態表單範本", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(TemplateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TemplateDto>> FromVersion([FromBody] CreateTemplateFromVersionRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.CreateTemplateFromVersionAsync(request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>修改範本</summary>
    [HttpPut("{id:guid}")]
    [Function("DfmUpdateTemplate", "修改範本", Order = 4, Description = "修改表單範本")]
    [RequiresPermission(TemplateManage, "維護動態表單範本", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(TemplateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TemplateDto>> Update(Guid id, [FromBody] TemplateInput input, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.SaveTemplateAsync(id, input, actor, ct).ConfigureAwait(false));
    }

    /// <summary>刪除範本</summary>
    [HttpDelete("{id:guid}")]
    [Function("DfmDeleteTemplate", "刪除範本", Order = 5, Description = "刪除表單範本")]
    [RequiresPermission(TemplateManage, "維護動態表單範本", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Delete(Guid id, CancellationToken ct = default) =>
        NoContentFrom(await catalog.DeleteTemplateAsync(id, ct).ConfigureAwait(false));
}
