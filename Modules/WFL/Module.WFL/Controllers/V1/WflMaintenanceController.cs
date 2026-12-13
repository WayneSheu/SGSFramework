using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.WFL.Controllers.V1;

/// <summary>工作流程維運作業（排程以系統帳號呼叫，亦可由工作流管理者手動執行）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/wf/maintenance")]
[ControllerTitle("流程維運", Icon = "fa-solid fa-stopwatch", Order = 6, Description = "簽核逾期巡檢等維運作業")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WflMaintenanceController(WorkflowSlaService sla) : WflControllerBase
{
    /// <summary>
    /// SLA 逾期巡檢：對已逾簽核期限的待辦發送提醒，並依節點設定升級給上層主管。
    /// 排程以系統帳號 scope: wfl.sla.patrol 每 15 分鐘呼叫；重複執行是冪等的（不會重複提醒或升級）。
    /// </summary>
    [HttpPost("sla-patrol")]
    [Function("WflSlaPatrol", "簽核逾期巡檢", Order = 1, Description = "提醒逾期待辦並依設定升級給上層主管")]
    [RequiresSystemScope("wfl.sla.patrol", Description = "簽核逾期巡檢（提醒與升級）", AllowUsers = true)]
    [RequiresPermission(ProcessAdmin, "手動執行簽核逾期巡檢", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(SlaPatrolResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SlaPatrolResultDto>> SlaPatrol(CancellationToken ct = default) =>
        Ok(await sla.PatrolAsync(ct).ConfigureAwait(false));
}
