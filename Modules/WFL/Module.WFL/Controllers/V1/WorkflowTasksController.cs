using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.WFL.Controllers.V1;

/// <summary>我的簽核待辦：僅需登入；一律以權杖中的使用者識別碼過濾（本人或有效代理人），無法處理他人待辦。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/wf/tasks")]
[ControllerTitle("我的待辦", Icon = "fa-solid fa-inbox", Order = 1, Description = "待簽核清單與簽核操作")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WorkflowTasksController(WorkflowQueryService queries, ApprovalDecisionService decisions, ApprovalAdjustmentService adjustments) : WflControllerBase
{
    /// <summary>查詢我的待辦（含代理）</summary>
    [HttpPost("search")]
    [AuthenticatedOnly]
    [Function("WflSearchTasks", "我的待辦", Icon = "fa-solid fa-inbox", Order = 1, Description = "待簽核清單（含職務代理）", IsMenu = true, Path = "/sgs.modules.wfl/tasks")]
    [ProducesResponseType(typeof(WflPage<TaskSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<WflPage<TaskSummaryDto>>> Search([FromBody] TaskSearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return Ok(await queries.SearchTasksAsync(request ?? new TaskSearchRequest(), actor, ct).ConfigureAwait(false));
    }

    /// <summary>待辦數（選單徽章）</summary>
    [HttpGet("pending-count")]
    [AuthenticatedOnly]
    [Function("WflPendingTaskCount", "待辦數", Order = 2, Description = "目前待簽核筆數")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    public async Task<ActionResult<int>> PendingCount(CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return Ok(await queries.CountPendingTasksAsync(actor, ct).ConfigureAwait(false));
    }

    /// <summary>簽核：同意 / 駁回 / 退回（駁回與退回須填意見）</summary>
    [HttpPost("{id:guid}/decide")]
    [AuthenticatedOnly]
    [Function("WflDecideTask", "簽核", Order = 3, Description = "同意、駁回或退回待辦")]
    [ProducesResponseType(typeof(DecideResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DecideResultDto>> Decide(Guid id, [FromBody] DecideRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await decisions.DecideAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>前加簽：原待辦暫停，請指定人員先回覆意見，全部回覆後恢復待處理（後加簽請於「同意」時帶 AddSignUserIds）</summary>
    [HttpPost("{id:guid}/add-sign")]
    [AuthenticatedOnly]
    [Function("WflAddSignTask", "前加簽", Order = 4, Description = "請他人先行審閱後再簽核")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> AddSign(Guid id, [FromBody] AddSignRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return NoContentFrom(await adjustments.AddSignAsync(id, request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>轉辦：把待辦改派給另一人</summary>
    [HttpPost("{id:guid}/transfer")]
    [AuthenticatedOnly]
    [Function("WflTransferTask", "轉辦", Order = 5, Description = "把待辦改派給他人處理")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> Transfer(Guid id, [FromBody] TransferRequest request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return NoContentFrom(await adjustments.TransferAsync(id, request, actor, ct).ConfigureAwait(false));
    }
}

/// <summary>流程實例：我的申請、流程明細與時間軸、抽單；管理者可監控全部流程。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/wf/processes")]
[ControllerTitle("簽核流程", Icon = "fa-solid fa-route", Order = 2, Description = "我的申請、流程時間軸與流程監控")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WorkflowProcessesController(WorkflowQueryService queries) : WflControllerBase
{
    /// <summary>查詢我申請的流程</summary>
    [HttpPost("search")]
    [AuthenticatedOnly]
    [Function("WflSearchMyProcesses", "我的申請", Icon = "fa-solid fa-paper-plane", Order = 1, Description = "我送出的簽核流程與進度", IsMenu = true, Path = "/sgs.modules.wfl/processes")]
    [ProducesResponseType(typeof(WflPage<ProcessSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<WflPage<ProcessSummaryDto>>> Search([FromBody] ProcessSearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return Ok(await queries.SearchProcessesAsync((request ?? new ProcessSearchRequest()) with { MineOnly = true }, actor, ct).ConfigureAwait(false));
    }

    /// <summary>流程監控：查詢全部流程（工作流管理者）</summary>
    [HttpPost("all/search")]
    [Function("WflSearchAllProcesses", "流程監控", Icon = "fa-solid fa-chart-gantt", Order = 2, Description = "查詢全部簽核流程（管理者）", IsMenu = true, Path = "/sgs.modules.wfl/monitor")]
    [RequiresPermission(ProcessAdmin, "監控與管理全部簽核流程", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(WflPage<ProcessSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<WflPage<ProcessSummaryDto>>> SearchAll([FromBody] ProcessSearchRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return Ok(await queries.SearchProcessesAsync((request ?? new ProcessSearchRequest()) with { MineOnly = false }, actor, ct).ConfigureAwait(false));
    }

    /// <summary>流程明細（關卡、待辦與時間軸）：申請人、相關簽核人與管理者可檢視</summary>
    [HttpGet("{id:guid}")]
    [AuthenticatedOnly]
    [Function("WflGetProcess", "流程明細", Order = 3, Description = "流程關卡與時間軸")]
    [ProducesResponseType(typeof(ProcessDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProcessDetailDto>> Get(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await queries.GetProcessAsync(id, actor, ct).ConfigureAwait(false));
    }

    /// <summary>流程變數唯讀檢視（敏感欄位遮罩、引擎內部狀態不顯示）</summary>
    [HttpGet("{id:guid}/variables")]
    [AuthenticatedOnly]
    [Function("WflGetProcessVariables", "流程變數", Order = 4, Description = "唯讀檢視流程變數（遮罩）")]
    [ProducesResponseType(typeof(IReadOnlyList<ProcessVariableDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProcessVariableDto>>> Variables(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await queries.GetVariablesAsync(id, actor, ct).ConfigureAwait(false));
    }

    /// <summary>批次改派：把某人在執行中流程的待辦改派給另一人（人員離職、長期請假；工作流管理者）</summary>
    [HttpPost("reassign")]
    [Function("WflReassignTasks", "批次改派待辦", Order = 5, Description = "人員離職時把在途待辦批次改派他人")]
    [RequiresPermission(ProcessAdmin, "批次改派在途簽核待辦", ActionCategory.Critical)]
    [ProducesResponseType(typeof(ReassignResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReassignResultDto>> Reassign([FromBody] ReassignRequest request, [FromServices] WorkflowReassignService reassign, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await reassign.ReassignAsync(request, actor, ct).ConfigureAwait(false));
    }

    /// <summary>依業務單查詢最近一筆流程（業務頁面嵌入時間軸）</summary>
    [HttpGet("by-business/{module}/{businessKey}")]
    [AuthenticatedOnly]
    [Function("WflGetProcessByBusiness", "業務單流程", Order = 4, Description = "依來源模組與單號查詢流程")]
    [ProducesResponseType(typeof(ProcessDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProcessDetailDto>> GetByBusiness(string module, string businessKey, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await queries.GetByBusinessKeyAsync(module, businessKey, actor, ct).ConfigureAwait(false));
    }

    /// <summary>同一業務單的流程歷程（含抽單、駁回後重送）</summary>
    [HttpGet("by-business/{module}/{businessKey}/history")]
    [AuthenticatedOnly]
    [Function("WflGetProcessHistory", "業務單流程歷程", Order = 6, Description = "同一業務單歷次送審的流程")]
    [ProducesResponseType(typeof(IReadOnlyList<ProcessSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProcessSummaryDto>>> GetHistory(string module, string businessKey, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return FromResult(await queries.GetHistoryAsync(module, businessKey, actor, ct).ConfigureAwait(false));
    }

    /// <summary>抽單（申請人或管理者）</summary>
    [HttpPost("{id:guid}/withdraw")]
    [AuthenticatedOnly]
    [Function("WflWithdrawProcess", "抽單", Order = 5, Description = "申請人撤回進行中的流程")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Withdraw(Guid id, [FromBody] WithdrawRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        return NoContentFrom(await queries.WithdrawAsync(id, request ?? new WithdrawRequest(null), actor, ct).ConfigureAwait(false));
    }
}
