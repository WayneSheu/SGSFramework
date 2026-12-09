using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>表單主檔維護（表單代碼、名稱、分類、可填寫角色、單號規則、啟用狀態）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/forms")]
[ControllerTitle("表單管理", Icon = "fa-solid fa-file-pen", Order = 1, Description = "動態表單定義與設計")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class FormsController(FormCatalogService catalog, SubmissionExportService exports) : DfmControllerBase
{
    /// <summary>查詢表單定義</summary>
    [HttpPost("search")]
    [Function("DfmSearchForms", "表單管理", Icon = "fa-solid fa-file-pen", Order = 1, Description = "動態表單定義與設計器", IsMenu = true, Path = "/sgs.modules.dfm/forms")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(DfmPage<FormDefinitionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<DfmPage<FormDefinitionDto>>> Search([FromBody] FormSearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return Ok(await catalog.SearchAsync((request ?? new FormSearchRequest()) with { FillableOnly = false }, actor, ct).ConfigureAwait(false));
    }

    /// <summary>查詢目前使用者可填寫的表單（已發佈、啟用且角色允許）</summary>
    [HttpPost("fillable/search")]
    [Function("DfmSearchFillableForms", "填寫表單", Icon = "fa-solid fa-pen-to-square", Order = 3, Description = "選擇已發佈的表單開始填寫", IsMenu = true, Path = "/sgs.modules.dfm/fill")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DfmPage<FormDefinitionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<DfmPage<FormDefinitionDto>>> SearchFillable([FromBody] FormSearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return Ok(await catalog.SearchAsync((request ?? new FormSearchRequest()) with { FillableOnly = true }, actor, ct).ConfigureAwait(false));
    }

    /// <summary>列印空白表單（目前發佈版，PDF）：供無法上線填寫時以紙本記錄</summary>
    [HttpGet("{id:guid}/blank-pdf")]
    [Function("DfmBlankFormPdf", "列印空白表單", Order = 8, Description = "下載目前發佈版的空白表單 PDF")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<ActionResult> BlankPdf(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var result = await exports.BlankPdfAsync(id, actor, ct).ConfigureAwait(false);
        return result.IsSuccess ? File(result.Value.Content, result.Value.ContentType, result.Value.FileName) : ProblemFrom(result.Error);
    }

    /// <summary>取得表單定義</summary>
    [HttpGet("{id:guid}")]
    [Function("DfmGetForm", "檢視表單定義", Order = 2, Description = "取得單一表單定義")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(FormDefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormDefinitionDto>> Get(Guid id, CancellationToken ct = default) =>
        FromResult(await catalog.GetAsync(id, ct).ConfigureAwait(false));

    /// <summary>建立表單（同時建立第一版草稿；可由範本建立）</summary>
    [HttpPost]
    [Function("DfmCreateForm", "新增表單", Order = 3, Description = "建立表單與第一版草稿")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(FormDefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormDefinitionDto>> Create([FromBody] CreateFormRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.CreateAsync(request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>修改表單主檔</summary>
    [HttpPut("{id:guid}")]
    [Function("DfmUpdateForm", "修改表單", Order = 4, Description = "修改表單名稱、分類、角色與單號規則")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(FormDefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormDefinitionDto>> Update(Guid id, [FromBody] UpdateFormRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.UpdateAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>啟用／停用表單</summary>
    [HttpPost("{id:guid}/enabled")]
    [Function("DfmSetFormEnabled", "啟停用表單", Order = 5, Description = "啟用或停用表單填寫")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(FormDefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormDefinitionDto>> SetEnabled(Guid id, [FromBody] SetEnabledRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.SetEnabledAsync(id, request.IsEnabled, actor, ct).ConfigureAwait(false));
    }

    /// <summary>列出表單的所有版本</summary>
    [HttpGet("{id:guid}/versions")]
    [Function("DfmListFormVersions", "表單版本清單", Order = 6, Description = "列出表單所有版本")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(IReadOnlyList<FormVersionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<FormVersionSummaryDto>>> Versions(Guid id, CancellationToken ct = default) =>
        Ok(await catalog.ListVersionsAsync(id, ct).ConfigureAwait(false));

    /// <summary>儲存草稿版本（若無開啟中的版本則建立新版）</summary>
    [HttpPost("{id:guid}/versions/draft")]
    [Function("DfmSaveFormDraft", "儲存表單草稿", Order = 7, Description = "儲存設計器內容為草稿版本")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(FormVersionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormVersionDto>> SaveDraft(Guid id, [FromBody] SaveDraftRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.SaveDraftAsync(id, request, actor, ct).ConfigureAwait(false));
    }
}
