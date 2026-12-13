using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.WFL.Controllers.V1;

/// <summary>組織簽核設定：部門主管、人員職級、核決矩陣與簽核人解析預覽（ORG 模組未提供的簽核屬性由工作流自管）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/wf/org-settings")]
[ControllerTitle("簽核設定", Icon = "fa-solid fa-sitemap", Order = 4, Description = "部門主管、職級與核決矩陣")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WorkflowOrgSettingsController(OrgSettingsService settings) : WflControllerBase
{
    [HttpGet("dept-managers")]
    [Function("WflListDeptManagers", "簽核設定", Icon = "fa-solid fa-sitemap", Order = 1, Description = "部門主管、職級與核決矩陣", IsMenu = true, Path = "/sgs.modules.wfl/org-settings")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(IReadOnlyList<DeptManagerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeptManagerDto>>> DeptManagers(CancellationToken ct = default) =>
        Ok(await settings.ListDeptManagersAsync(ct).ConfigureAwait(false));

    [HttpPost("dept-managers")]
    [Function("WflSaveDeptManager", "設定部門主管", Order = 2, Description = "新增或變更部門主管")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(DeptManagerDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DeptManagerDto>> SaveDeptManager([FromBody] SaveDeptManagerRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await settings.SaveDeptManagerAsync(request, actor, ct).ConfigureAwait(false));
    }

    [HttpDelete("dept-managers/{id:guid}")]
    [Function("WflDeleteDeptManager", "移除部門主管", Order = 3, Description = "移除部門主管設定")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> DeleteDeptManager(Guid id, CancellationToken ct = default) =>
        NoContentFrom(await settings.DeleteDeptManagerAsync(id, ct).ConfigureAwait(false));

    [HttpGet("job-levels")]
    [Function("WflListJobLevels", "人員職級", Order = 4, Description = "核決用人員職級清單")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(IReadOnlyList<UserJobLevelDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<UserJobLevelDto>>> JobLevels(CancellationToken ct = default) =>
        Ok(await settings.ListJobLevelsAsync(ct).ConfigureAwait(false));

    [HttpPost("job-levels")]
    [Function("WflSaveJobLevel", "設定人員職級", Order = 5, Description = "新增或變更人員職級")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(UserJobLevelDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<UserJobLevelDto>> SaveJobLevel([FromBody] SaveUserJobLevelRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await settings.SaveJobLevelAsync(request, actor, ct).ConfigureAwait(false));
    }

    [HttpDelete("job-levels/{userId}")]
    [Function("WflDeleteJobLevel", "移除人員職級", Order = 6, Description = "移除人員職級設定")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> DeleteJobLevel(string userId, CancellationToken ct = default) =>
        NoContentFrom(await settings.DeleteJobLevelAsync(userId, ct).ConfigureAwait(false));

    [HttpGet("matrix")]
    [Function("WflListMatrix", "核決矩陣", Order = 7, Description = "依單據類型與金額的最低核決職級")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(IReadOnlyList<ApprovalMatrixDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ApprovalMatrixDto>>> Matrix(CancellationToken ct = default) =>
        Ok(await settings.ListMatrixAsync(ct).ConfigureAwait(false));

    [HttpPost("matrix")]
    [Function("WflCreateMatrix", "新增核決規則", Order = 8, Description = "新增核決矩陣規則")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(ApprovalMatrixDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApprovalMatrixDto>> CreateMatrix([FromBody] SaveApprovalMatrixRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await settings.SaveMatrixAsync(null, request, actor, ct).ConfigureAwait(false));
    }

    [HttpPut("matrix/{id:guid}")]
    [Function("WflUpdateMatrix", "修改核決規則", Order = 9, Description = "修改核決矩陣規則")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(ApprovalMatrixDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApprovalMatrixDto>> UpdateMatrix(Guid id, [FromBody] SaveApprovalMatrixRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await settings.SaveMatrixAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    [HttpDelete("matrix/{id:guid}")]
    [Function("WflDeleteMatrix", "刪除核決規則", Order = 10, Description = "刪除核決矩陣規則")]
    [RequiresPermission(OrgManage, "維護簽核組織設定", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> DeleteMatrix(Guid id, CancellationToken ct = default) =>
        NoContentFrom(await settings.DeleteMatrixAsync(id, ct).ConfigureAwait(false));

    /// <summary>簽核人解析預覽：以指定申請人試算簽核關卡會指派給誰</summary>
    [HttpPost("resolve-preview")]
    [Function("WflResolvePreview", "簽核人預覽", Order = 11, Description = "試算簽核關卡的簽核人與代理人")]
    [RequiresPermission(DefinitionRead, "檢視流程定義")]
    [ProducesResponseType(typeof(ResolvePreviewDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ResolvePreviewDto>> Preview([FromBody] ResolvePreviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 未指定申請人時以操作者本人試算
        if (string.IsNullOrWhiteSpace(request.InitiatorUserId))
        {
            var actor = await ActorAsync(ct).ConfigureAwait(false);
            request = request with { InitiatorUserId = actor.UserId };
        }

        return FromResult(await settings.PreviewAsync(request, ct).ConfigureAwait(false));
    }
}

/// <summary>職務代理：使用者可設定自己請假期間的代理人；具簽核設定權限者可替任何人設定。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/wf/proxies")]
[ControllerTitle("職務代理", Icon = "fa-solid fa-user-clock", Order = 5, Description = "請假期間的簽核代理人")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WorkflowProxiesController(OrgSettingsService settings) : WflControllerBase
{
    [HttpPost("search")]
    [AuthenticatedOnly]
    [Function("WflSearchProxies", "職務代理", Icon = "fa-solid fa-user-clock", Order = 1, Description = "我的職務代理設定", IsMenu = true, Path = "/sgs.modules.wfl/proxies")]
    [ProducesResponseType(typeof(WflPage<UserProxyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<WflPage<UserProxyDto>>> Search([FromBody] ProxySearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ProxyActorAsync(ct).ConfigureAwait(false);
        return Ok(await settings.SearchProxiesAsync(request ?? new ProxySearchRequest(), actor, ct).ConfigureAwait(false));
    }

    [HttpPost]
    [AuthenticatedOnly]
    [Function("WflCreateProxy", "新增職務代理", Order = 2, Description = "設定代理人與期間")]
    [ProducesResponseType(typeof(UserProxyDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<UserProxyDto>> Create([FromBody] SaveUserProxyRequest request, CancellationToken ct = default)
    {
        var actor = await ProxyActorAsync(ct).ConfigureAwait(false);
        return FromResult(await settings.SaveProxyAsync(null, request, actor, ct).ConfigureAwait(false));
    }

    [HttpPut("{id:guid}")]
    [AuthenticatedOnly]
    [Function("WflUpdateProxy", "修改職務代理", Order = 3, Description = "修改代理人與期間")]
    [ProducesResponseType(typeof(UserProxyDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<UserProxyDto>> Update(Guid id, [FromBody] SaveUserProxyRequest request, CancellationToken ct = default)
    {
        var actor = await ProxyActorAsync(ct).ConfigureAwait(false);
        return FromResult(await settings.SaveProxyAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    [HttpDelete("{id:guid}")]
    [AuthenticatedOnly]
    [Function("WflDeleteProxy", "刪除職務代理", Order = 4, Description = "刪除代理設定")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Delete(Guid id, CancellationToken ct = default)
    {
        var actor = await ProxyActorAsync(ct).ConfigureAwait(false);
        return NoContentFrom(await settings.DeleteProxyAsync(id, actor, ct).ConfigureAwait(false));
    }

    /// <summary>代理設定的「管理者」為具簽核組織設定權限者（WFL.ORG.MANAGE）</summary>
    private async Task<WflActor> ProxyActorAsync(CancellationToken ct)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        var auth = HttpContext.RequestServices.GetRequiredService<SGSFramework.AuthTokenBucket.Abstractions.IPermissionAuthorizationService>();
        var orgAdmin = await auth.HasPermissionAsync(User, OrgManage, ct).ConfigureAwait(false);
        return actor with { IsWorkflowAdmin = orgAdmin };
    }
}
