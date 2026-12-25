using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Services;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.WFL.Controllers.V1;

/// <summary>流程定義版本（Maker-Checker）：草稿 → 送審 → 他人核准發佈；發佈後不可修改，在途流程固定使用起單版本。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/wf/definitions")]
[ControllerTitle("流程定義", Icon = "fa-solid fa-diagram-project", Order = 3, Description = "流程定義設計、版本與發佈核准")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WorkflowDefinitionsController(WorkflowDefinitionService definitions) : WflControllerBase
{
    [HttpPost("search")]
    [Function("WflSearchDefinitions", "流程定義", Icon = "fa-solid fa-diagram-project", Order = 1, Description = "流程定義清單與版本", IsMenu = true, Path = "/sgs.modules.wfl/definitions")]
    [RequiresPermission(DefinitionRead, "檢視流程定義")]
    [ProducesResponseType(typeof(WflPage<DefinitionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<WflPage<DefinitionSummaryDto>>> Search([FromBody] DefinitionSearchRequest? request, CancellationToken ct = default) =>
        Ok(await definitions.SearchAsync(request ?? new DefinitionSearchRequest(), ct).ConfigureAwait(false));

    /// <summary>待審核的流程定義版本（審核匣）</summary>
    [HttpPost("approvals/search")]
    [Function("WflSearchDefinitionApprovals", "流程定義審核", Icon = "fa-solid fa-clipboard-check", Order = 2, Description = "待核准發佈的流程定義版本", IsMenu = true, Path = "/sgs.modules.wfl/definition-approvals")]
    [RequiresPermission(DefinitionApprove, "核准發佈流程定義", ActionCategory.Critical)]
    [ProducesResponseType(typeof(WflPage<DefinitionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<WflPage<DefinitionSummaryDto>>> SearchApprovals([FromBody] DefinitionSearchRequest? request, CancellationToken ct = default) =>
        Ok(await definitions.SearchAsync((request ?? new DefinitionSearchRequest()) with { Status = DefinitionStatus.PendingApproval, LatestOnly = false }, ct).ConfigureAwait(false));

    [HttpGet("{id:guid}")]
    [Function("WflGetDefinition", "檢視流程定義", Order = 3, Description = "取得流程定義版本內容")]
    [RequiresPermission(DefinitionRead, "檢視流程定義")]
    [ProducesResponseType(typeof(DefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDto>> Get(Guid id, CancellationToken ct = default) =>
        FromResult(await definitions.GetAsync(id, ct).ConfigureAwait(false));

    [HttpGet("versions/{definitionKey}")]
    [Function("WflDefinitionVersions", "流程定義版本", Order = 4, Description = "列出定義鍵的所有版本")]
    [RequiresPermission(DefinitionRead, "檢視流程定義")]
    [ProducesResponseType(typeof(IReadOnlyList<DefinitionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DefinitionSummaryDto>>> Versions(string definitionKey, CancellationToken ct = default) =>
        Ok(await definitions.VersionsAsync(definitionKey, ct).ConfigureAwait(false));

    /// <summary>比對同一定義鍵兩個版本的差異（節點新增、移除與欄位變更）</summary>
    [HttpGet("diff")]
    [Function("WflDiffDefinitions", "流程定義版本差異", Order = 4, Description = "比對兩個版本的節點差異")]
    [RequiresPermission(DefinitionRead, "檢視流程定義")]
    [ProducesResponseType(typeof(DefinitionDiffDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDiffDto>> Diff([FromQuery] Guid fromId, [FromQuery] Guid toId, CancellationToken ct = default) =>
        FromResult(await definitions.DiffAsync(fromId, toId, ct).ConfigureAwait(false));

    /// <summary>驗證流程定義（不寫入）</summary>
    [HttpPost("validate")]
    [Function("WflValidateDefinition", "驗證流程定義", Order = 5, Description = "檢查流程定義結構")]
    [RequiresPermission(DefinitionRead, "檢視流程定義")]
    [ProducesResponseType(typeof(ValidationResultDto), StatusCodes.Status200OK)]
    public ActionResult<ValidationResultDto> Validate([FromBody] ValidateDefinitionRequest request) =>
        Ok(WorkflowDefinitionService.ValidateJson(request?.DefinitionJson));

    [HttpPost]
    [Function("WflCreateDefinition", "新增流程定義", Order = 6, Description = "建立流程定義草稿或新版本")]
    [RequiresPermission(DefinitionManage, "維護流程定義", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(DefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDto>> Create([FromBody] SaveDefinitionRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await definitions.CreateAsync(request, actor, ct).ConfigureAwait(false));
    }

    [HttpPut("{id:guid}")]
    [Function("WflUpdateDefinition", "編修流程定義", Order = 7, Description = "編修草稿版本")]
    [RequiresPermission(DefinitionManage, "維護流程定義", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(DefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDto>> Update(Guid id, [FromBody] SaveDefinitionRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await definitions.UpdateAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    [HttpPost("{id:guid}/submit")]
    [Function("WflSubmitDefinition", "送審流程定義", Order = 8, Description = "送出流程定義版本待核准")]
    [RequiresPermission(DefinitionManage, "維護流程定義", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(DefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDto>> Submit(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await definitions.SubmitAsync(id, actor, ct).ConfigureAwait(false));
    }

    [HttpPost("{id:guid}/cancel")]
    [Function("WflCancelDefinition", "撤回送審", Order = 9, Description = "送審者撤回待審版本")]
    [RequiresPermission(DefinitionManage, "維護流程定義", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(DefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDto>> Cancel(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await definitions.CancelSubmitAsync(id, actor, ct).ConfigureAwait(false));
    }

    [HttpPost("{id:guid}/approve")]
    [Function("WflApproveDefinition", "核准流程定義", Order = 10, Description = "核准並發佈流程定義版本")]
    [RequiresPermission(DefinitionApprove, "核准發佈流程定義", ActionCategory.Critical)]
    [ProducesResponseType(typeof(DefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDto>> Approve(Guid id, [FromBody] ReviewRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await definitions.ApproveAsync(id, request ?? new ReviewRequest(null), actor, ct).ConfigureAwait(false));
    }

    [HttpPost("{id:guid}/reject")]
    [Function("WflRejectDefinition", "駁回流程定義", Order = 11, Description = "駁回流程定義版本（須填理由）")]
    [RequiresPermission(DefinitionApprove, "核准發佈流程定義", ActionCategory.Critical)]
    [ProducesResponseType(typeof(DefinitionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DefinitionDto>> Reject(Guid id, [FromBody] ReviewRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await definitions.RejectAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    [HttpDelete("{id:guid}")]
    [Function("WflDeleteDefinition", "刪除流程定義草稿", Order = 12, Description = "刪除未發佈的版本")]
    [RequiresPermission(DefinitionManage, "維護流程定義", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Delete(Guid id, CancellationToken ct = default) =>
        NoContentFrom(await definitions.DeleteAsync(id, ct).ConfigureAwait(false));
}
