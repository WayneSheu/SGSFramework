using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AIC.Application.Options;
using SGS.Modules.AIC.Application.Services;
using SGS.Modules.AIC.Application.Strategies;
using SGS.Modules.AIC.Application.Telemetry;
using SGS.Modules.AIC.Application.Tidal;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Controllers.Base;

namespace SGS.Modules.AIC.Controllers.V1;

/// <summary>算力總覽；不含節點位址與金鑰。</summary>
/// <param name="OffPeakUntilUtc">目前離峰時段的結束時間；尖峰時為 null。</param>
/// <param name="Saturated">是否處於滿載溢出狀態。</param>
public sealed record ComputeOverviewDto(AiSchedulerStatus Scheduler, string PlacementStrategy, string NodeSelection, int ReservedCriticalSlots,
    bool Saturated, DateTimeOffset? OffPeakUntilUtc, IReadOnlyList<BatchLeaseInfo> BatchLeases);

/// <summary>任務現況與節點閒置率。</summary>
/// <param name="SinceUtc">開始累積統計的時間（服務啟動時間），統計最多涵蓋 24 小時。</param>
public sealed record ComputeTasksDto(ComputeTasks Tasks, IReadOnlyList<NodeIdle> Idle, IReadOnlyList<BatchLeaseInfo> BatchLeases, DateTimeOffset SinceUtc);

/// <param name="Points">數值依序為使用率、VRAM 比例、溫度、功耗、NVLink 流量。</param>
public sealed record GpuHistoryDto(string GpuId, IReadOnlyList<HistoryPoint> Points);

public sealed record NodeDispatchRequest(bool Drained);

public sealed record BatchLeaseRequest
{
    /// <summary>指定節點；空白＝由系統挑選可出租的節點。</summary>
    [StringLength(100)]
    public string? NodeName { get; init; }

    [Required, StringLength(200, MinimumLength = 1)]
    public string Purpose { get; init; } = string.Empty;

    /// <summary>作業類型：<c>Batch</c>（預設）或 <c>Training</c>。</summary>
    [EnumDataType(typeof(BatchLeaseKind))]
    public BatchLeaseKind Kind { get; init; }

    /// <summary>沒有可用節點時是否排隊等候；false 則立即回覆 409。</summary>
    public bool Wait { get; init; }
}

/// <summary>算力節點與外部批次租約（微調、離線批次）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/ai-compute")]
[ControllerTitle("AI 算力節點", Icon = "fa-solid fa-server", Order = 2, Description = "AI 節點負載、離峰時段與外部批次租約")]
[Produces(MediaTypeNames.Application.Json)]
[RequestSizeLimit(16 * 1024)]
public sealed class AiComputeOperationsController(AiTaskScheduler scheduler, HardwareMonitor hardware, MetricHistory history, SaturationGate gate, TidalSchedule tidal,
    IOptionsMonitor<AiComputeOptions> options, ILogger<AiComputeOperationsController> logger) : ApiControllerBase
{
    /// <summary>算力總覽</summary>
    [HttpGet("status")]
    [Function("GetAiComputeOverview", "AI 算力總覽", Icon = "fa-solid fa-server", Order = 1, Description = "節點負載、佇列、離峰時段與外部租約", IsMenu = true, Path = "/sgs.modules.aic/ai-compute")]
    [RequiresPermission("AIC.NODE.READ", "檢視 AI 算力節點")]
    [ProducesResponseType(typeof(ComputeOverviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult GetOverview()
    {
        var o = options.CurrentValue;
        return Ok(new ComputeOverviewDto(scheduler.GetStatus(), o.Placement.Strategy, o.NodeSelection, o.ReservedCriticalSlots, gate.IsActive, tidal.OffPeakUntil(), scheduler.GetBatchLeases()));
    }

    /// <summary>GPU 使用率、溫度、功耗與互連流量</summary>
    [HttpGet("hardware")]
    [Function("GetAiComputeHardware", "AI 算力硬體狀態", Icon = "fa-solid fa-temperature-half", Order = 6, Description = "GPU 使用率、溫度、功耗與互連流量")]
    [RequiresPermission("AIC.NODE.READ", "檢視 AI 算力節點")]
    [ProducesResponseType(typeof(HardwareOverview), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult GetHardware() => Ok(hardware.GetOverview());

    /// <summary>各 GPU 最近 1～24 小時的趨勢</summary>
    [HttpGet("hardware/history")]
    [Function("GetAiComputeHardwareHistory", "AI 算力硬體趨勢", Icon = "fa-solid fa-chart-line", Order = 7, Description = "GPU 使用率、溫度與功耗趨勢")]
    [RequiresPermission("AIC.NODE.READ", "檢視 AI 算力節點")]
    [ProducesResponseType(typeof(IReadOnlyList<GpuHistoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult GetHardwareHistory([FromQuery, Range(1, 24)] int hours = 1) =>
        Ok(hardware.GetOverview().Hosts.SelectMany(h => h.Gpus).Select(g => new GpuHistoryDto(g.Id, history.Get(HardwareMonitor.GpuKey(g.Id), TimeSpan.FromHours(hours)))).ToList());

    /// <summary>執行中與排隊中的推論、外部作業與節點閒置率</summary>
    [HttpGet("tasks")]
    [Function("GetAiComputeTasks", "AI 算力任務", Icon = "fa-solid fa-list-check", Order = 8, Description = "推論與訓練任務的排隊、執行時間與閒置率")]
    [RequiresPermission("AIC.NODE.READ", "檢視 AI 算力節點")]
    [ProducesResponseType(typeof(ComputeTasksDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult GetTasks() => Ok(new ComputeTasksDto(scheduler.GetTasks(), scheduler.GetIdleRates(), scheduler.GetBatchLeases(), history.StartedAt));

    /// <summary>停止或恢復節點派工；進行中的推論不受影響，服務重新啟動後恢復派工</summary>
    [HttpPut("nodes/{name}/dispatch-state")]
    [Function("SetAiNodeDispatch", "停止或恢復節點派工", Icon = "fa-solid fa-power-off", Order = 2, Description = "維護節點前停止派送新的推論")]
    [RequiresPermission("AIC.NODE.MANAGE", "管理 AI 算力節點", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(ComputeOverviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public IActionResult SetDispatchState(string name, [FromBody] NodeDispatchRequest request)
    {
        if (!scheduler.SetDrained(name, request.Drained)) return NotFoundProblem("找不到節點", "節點不存在或已停用。");
        // 節點已確認存在於組態，名稱不是任意輸入
        logger.LogWarning("[AUDIT] 管理員 {Actor} 變更 AI 節點 {Node} 的派工狀態：Drained={Drained}", CurrentUsername, name, request.Drained);
        return GetOverview();
    }

    /// <summary>申請外部批次租約</summary>
    /// <remarks>回應的 phase 為 Draining 時請持續送出心跳，直到 Active 才可停止推論引擎。wait 為 true 時可能回覆 Queued，同樣須持續送出心跳。Yielding 表示應儲存進度並歸還。</remarks>
    [HttpPost("batch-leases")]
    [Function("CreateAiBatchLease", "申請 AI 批次租約", Icon = "fa-solid fa-key", Order = 3, Description = "離峰時段出租節點給微調或離線批次作業")]
    [RequiresSystemScope("aic.lease.manage", Description = "申請、延續與歸還 AI 節點租約", AllowUsers = true)]
    [RequiresPermission("AIC.NODE.MANAGE", "管理 AI 算力節點", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(BatchLeaseInfo), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public IActionResult CreateLease([FromBody] BatchLeaseRequest request)
    {
        var node = string.IsNullOrWhiteSpace(request.NodeName) ? null : request.NodeName.Trim();
        if (scheduler.CreateBatchLease(node, CurrentUsername, request.Purpose.Trim(), request.Kind, request.Wait) is not { } lease)
            return Problem(title: "沒有可出租的節點", detail: "目前不是離峰時段、節點已出租，或沒有 Flex／Batch 節點。", statusCode: StatusCodes.Status409Conflict);
        logger.LogWarning("[AUDIT] {Actor} 申請 AI 批次租約 {LeaseId}：節點 {Node}，狀態 {Phase}。", CurrentUsername, lease.Id, lease.NodeName, lease.Phase);
        return StatusCode(StatusCodes.Status201Created, lease);
    }

    /// <summary>更新心跳並取得最新狀態與交還期限</summary>
    [HttpPut("batch-leases/{id:guid}/heartbeat")]
    [Function("HeartbeatAiBatchLease", "AI 批次租約心跳", Icon = "fa-solid fa-heart-pulse", Order = 4, Description = "延續租約；404 表示租約已失效，須停止作業")]
    [RequiresSystemScope("aic.lease.manage", Description = "申請、延續與歸還 AI 節點租約", AllowUsers = true)]
    [RequiresPermission("AIC.NODE.MANAGE", "管理 AI 算力節點", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(BatchLeaseInfo), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public IActionResult Heartbeat(Guid id) => scheduler.HeartbeatBatchLease(id) is { } lease ? Ok(lease) : LeaseNotFound();

    /// <summary>歸還節點；引擎通過健康檢查後恢復派工</summary>
    [HttpDelete("batch-leases/{id:guid}")]
    [Function("ReleaseAiBatchLease", "歸還 AI 批次租約", Icon = "fa-solid fa-rotate-left", Order = 5, Description = "結束外部作業並歸還節點")]
    [RequiresSystemScope("aic.lease.manage", Description = "申請、延續與歸還 AI 節點租約", AllowUsers = true)]
    [RequiresPermission("AIC.NODE.MANAGE", "管理 AI 算力節點", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public IActionResult ReleaseLease(Guid id)
    {
        if (!scheduler.ReleaseBatchLease(id)) return LeaseNotFound();
        logger.LogWarning("[AUDIT] {Actor} 歸還 AI 批次租約 {LeaseId}。", CurrentUsername, id);
        return NoContent();
    }

    private ObjectResult LeaseNotFound() => NotFoundProblem("租約不存在", "租約已歸還、心跳逾時或服務已重新啟動，請停止作業後重新申請。");

    private ObjectResult NotFoundProblem(string title, string detail) => Problem(title: title, detail: detail, statusCode: StatusCodes.Status404NotFound);
}
