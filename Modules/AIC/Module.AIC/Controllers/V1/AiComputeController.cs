using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Results;

namespace SGS.Modules.AIC.Controllers.V1;

/// <summary>
/// AI 算力排程管理：查看本機 GPU 槽位與等待佇列、手動解除會議互斥鎖
/// （桌面端異常閃退未送出結束訊號時，免等 4 小時 TTL）。
/// API 路由沿用 system/ai-compute 以維持相容。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/system/ai-compute")]
[ControllerTitle("AI 算力排程", Icon = "fa-solid fa-microchip", Order = 1, Description = "查看本機 AI 算力排程狀態並手動解除會議互斥鎖")]
[RequiresPermission("AIC.COMPUTE.MANAGE", "AI 算力排程管理", ActionCategory.Administrative)]
[Produces(MediaTypeNames.Application.Json)]
public sealed class AiComputeController(IAiTaskScheduler scheduler, ILogger<AiComputeController> logger) : ApiControllerBase
{
    /// <summary>取得目前算力排程狀態</summary>
    [HttpGet]
    [Function("GetAiComputeStatus", "查詢 AI 算力排程狀態", Icon = "fa-solid fa-microchip", Order = 1, Description = "GPU 槽位是否佔用、High/Low 等待數、會議互斥鎖狀態與到期時間")]
    [RequiresPermission("AIC.COMPUTE.MANAGE")]
    [EndpointSummary("查詢 AI 算力排程狀態")]
    [ProducesResponseType(typeof(Result<AiSchedulerStatus>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult GetStatus() => HandleResult(Result.Success(scheduler.GetStatus()));

    /// <summary>強制解除會議互斥鎖</summary>
    [HttpDelete("meeting-state")]
    [Function("ClearMeetingState", "解除會議互斥鎖", Icon = "fa-solid fa-unlock", Order = 2, Description = "強制解除會議收音互斥鎖，恢復背景 AI 解析")]
    [RequiresPermission("AIC.COMPUTE.MANAGE")]
    [EndpointSummary("強制解除會議互斥鎖")]
    [ProducesResponseType(typeof(Result<AiSchedulerStatus>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult ClearMeetingState()
    {
        var cleared = scheduler.ClearMeetingActive(null);
        // 稽核：管理員操作（不含任何會議內容）
        logger.LogWarning("[AUDIT] 管理員 {Actor} 手動解除 AI 會議互斥鎖（原本{State}）。", CurrentUsername, cleared ? "鎖定中" : "未鎖定");
        return HandleResult(Result.Success(scheduler.GetStatus()));
    }
}
