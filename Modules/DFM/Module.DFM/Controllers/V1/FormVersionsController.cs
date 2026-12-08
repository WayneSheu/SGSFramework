using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.DynamicForms.Builder;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>表單版本生命週期（Maker-Checker）：草稿 → 送審 → 他人核准發佈；發佈後不可修改。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/versions")]
[ControllerTitle("表單審核", Icon = "fa-solid fa-clipboard-check", Order = 2, Description = "表單版本送審與核准")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class FormVersionsController(FormCatalogService catalog) : DfmControllerBase
{
    /// <summary>查詢版本（審核匣：Status=PendingApproval）</summary>
    [HttpPost("search")]
    [Function("DfmSearchVersions", "表單審核", Icon = "fa-solid fa-clipboard-check", Order = 2, Description = "表單版本送審與核准匣", IsMenu = true, Path = "/sgs.modules.dfm/approvals")]
    [RequiresPermission(FormApprove, "核准動態表單版本", ActionCategory.Critical)]
    [ProducesResponseType(typeof(DfmPage<FormVersionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<DfmPage<FormVersionSummaryDto>>> Search([FromBody] VersionSearchRequest? request, CancellationToken ct = default) =>
        Ok(await catalog.SearchVersionsAsync(request ?? new VersionSearchRequest(), ct).ConfigureAwait(false));

    /// <summary>取得版本內容（設計模型與編譯後 Schema）</summary>
    [HttpGet("{id:guid}")]
    [Function("DfmGetVersion", "檢視表單版本", Order = 1, Description = "取得表單版本內容")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(FormVersionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormVersionDto>> Get(Guid id, CancellationToken ct = default) =>
        FromResult(await catalog.GetVersionAsync(id, ct).ConfigureAwait(false));

    /// <summary>編譯／驗證設計模型（不寫入）</summary>
    [HttpPost("compile")]
    [Function("DfmCompileForm", "驗證表單設計", Order = 2, Description = "編譯設計模型並回傳錯誤")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(CompileResultDto), StatusCodes.Status200OK)]
    public ActionResult<CompileResultDto> Compile([FromBody] FormBuilderModel builder) =>
        Ok(catalog.Compile(builder));

    /// <summary>送審（伺服器重新編譯；若停用審核則直接發佈）</summary>
    [HttpPost("{id:guid}/submit")]
    [Function("DfmSubmitVersion", "送審表單版本", Order = 3, Description = "送出表單版本待核准")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(FormVersionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormVersionDto>> Submit(Guid id, [FromBody] SubmitVersionRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.SubmitVersionAsync(id, request ?? new SubmitVersionRequest(null), actor, ct).ConfigureAwait(false));
    }

    /// <summary>撤回自己送審的版本</summary>
    [HttpPost("{id:guid}/cancel")]
    [Function("DfmCancelVersion", "撤回表單送審", Order = 4, Description = "送審者撤回待審版本")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(FormVersionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormVersionDto>> Cancel(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.CancelVersionAsync(id, actor, ct).ConfigureAwait(false));
    }

    /// <summary>核准發佈（不可核准自己送審的版本；舊發佈版自動封存）</summary>
    [HttpPost("{id:guid}/approve")]
    [Function("DfmApproveVersion", "核准表單版本", Order = 5, Description = "核准並發佈表單版本")]
    [RequiresPermission(FormApprove, "核准動態表單版本", ActionCategory.Critical)]
    [ProducesResponseType(typeof(FormVersionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormVersionDto>> Approve(Guid id, [FromBody] ReviewRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.ApproveAsync(id, request ?? new ReviewRequest(null), actor, ct).ConfigureAwait(false));
    }

    /// <summary>駁回（須填理由）</summary>
    [HttpPost("{id:guid}/reject")]
    [Function("DfmRejectVersion", "駁回表單版本", Order = 6, Description = "駁回表單版本")]
    [RequiresPermission(FormApprove, "核准動態表單版本", ActionCategory.Critical)]
    [ProducesResponseType(typeof(FormVersionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FormVersionDto>> Reject(Guid id, [FromBody] ReviewRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await catalog.RejectAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>捨棄草稿／駁回版本</summary>
    [HttpDelete("{id:guid}")]
    [Function("DfmDiscardVersion", "捨棄表單草稿", Order = 7, Description = "刪除尚未發佈的草稿或駁回版本")]
    [RequiresPermission(FormManage, "維護動態表單", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Discard(Guid id, CancellationToken ct = default) =>
        NoContentFrom(await catalog.DiscardDraftAsync(id, ct).ConfigureAwait(false));
}
