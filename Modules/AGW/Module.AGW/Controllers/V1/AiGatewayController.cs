using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.AGW.Application.Options;
using SGS.Modules.AGW.Application.Pipeline;
using SGS.Modules.AGW.Application.Routing;
using SGS.Modules.AGW.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.Ai;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.AGW.Controllers.V1;

/// <summary>閘道狀態；不含位址與金鑰。</summary>
public sealed record GatewayStatusDto(bool Enabled, string Strategy, bool CloudEnabled, decimal CloudMonthlyCostLimit, string GuardMode,
    bool CacheEnabled, int CacheEntries, IReadOnlyList<GatewayTargetDto> Targets);

public sealed record GatewayTargetDto(string Name, bool IsCloud, string Model, IReadOnlyList<string> Tiers, int Order, string CircuitState,
    decimal InputCostPer1K, decimal OutputCostPer1K);

public sealed record UsagePurgeDto(int PurgedRecords);

public sealed record CacheClearDto(int ClearedEntries);

/// <summary>AI 閘道管理：目標狀態、用量彙總、預算與快取。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/ai-gateway")]
[ControllerTitle("AI 閘道", Icon = "fa-solid fa-route", Order = 28, Description = "AI 模型路由狀態、用量統計與預算管理")]
[Produces(MediaTypeNames.Application.Json)]
[RequestSizeLimit(64 * 1024)]
public sealed class AiGatewayController(
    TargetCatalog catalog, TargetRoutingChatClient router, SemanticCache cache, BudgetService budgets, UsageQueryService usage, InsightService insights, GatewaySettingsService settings,
    IOptionsMonitor<AiGatewayOptions> core, IOptionsMonitor<AgwOptions> options, ILogger<AiGatewayController> logger) : ApiControllerBase
{
    /// <summary>目標與斷路狀態</summary>
    [HttpGet("status")]
    [Function("GetAiGatewayStatus", "AI 閘道狀態", Icon = "fa-solid fa-route", Order = 1, Description = "檢視 AI 目標、路由策略與斷路狀態", IsMenu = true, Path = "/sgs.modules.agw/ai-gateway")]
    [RequiresPermission("AGW.GATEWAY.READ", "檢視 AI 閘道狀態")]
    [ProducesResponseType(typeof(GatewayStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult GetStatus()
    {
        var gateway = core.CurrentValue;
        var agw = options.CurrentValue;
        return Ok(new GatewayStatusDto(gateway.Enabled, agw.Routing.Strategy, gateway.Cloud.Enabled, agw.Governance.CloudMonthlyCostLimit, agw.Guard.Mode.ToString(),
            agw.Cache.Enabled, cache.Count,
            catalog.Current.Targets.Select(t => new GatewayTargetDto(t.Name, t.IsCloud, t.Endpoint.Model, t.Tiers.Order().Select(x => x.ToString()).ToList(), t.Order,
                router.GetCircuitState(t), t.InputCostPer1K, t.OutputCostPer1K)).ToList()));
    }

    /// <summary>用量彙總（分頁）</summary>
    [HttpPost("usage/search")]
    [Function("SearchAiUsage", "AI 用量統計", Icon = "fa-solid fa-chart-column", Order = 2, Description = "依日期、模組、實驗室、專案或目標彙總 AI 用量與成本")]
    [RequiresPermission("AGW.USAGE.READ", "檢視 AI 用量")]
    [ProducesResponseType(typeof(UsagePage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> SearchUsage([FromBody] UsageQuery query, CancellationToken cancellationToken = default) =>
        Ok(await usage.SearchAsync(query, cancellationToken).ConfigureAwait(false));

    /// <summary>快取、錯誤備援與護欄統計</summary>
    [HttpPost("insights/search")]
    [Function("GetAiGatewayInsights", "AI 閘道成效統計", Icon = "fa-solid fa-chart-pie", Order = 9, Description = "快取命中率、錯誤分類、備援成效與資安護欄統計")]
    [RequiresPermission("AGW.USAGE.READ", "檢視 AI 閘道成效統計")]
    [ProducesResponseType(typeof(InsightDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetInsights([FromBody] InsightQuery query, CancellationToken cancellationToken = default) =>
        Ok(await insights.GetInsightsAsync(query, cancellationToken).ConfigureAwait(false));

    /// <summary>查詢單筆呼叫（分頁）；不含提示詞與回應內容</summary>
    [HttpPost("traces/search")]
    [Function("SearchAiTraces", "AI 呼叫追蹤", Icon = "fa-solid fa-magnifying-glass-chart", Order = 10, Description = "查詢每次 AI 呼叫的結果、備援與護欄處置")]
    [RequiresPermission("AGW.TRACE.READ", "檢視 AI 呼叫追蹤")]
    [ProducesResponseType(typeof(TracePage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> SearchTraces([FromBody] TraceQuery query, CancellationToken cancellationToken = default) =>
        Ok(await insights.SearchTracesAsync(query, cancellationToken).ConfigureAwait(false));

    /// <summary>單筆呼叫的處理步驟</summary>
    [HttpGet("traces/{id:long}")]
    [Function("GetAiTrace", "AI 呼叫追蹤明細", Icon = "fa-solid fa-timeline", Order = 11, Description = "檢視單次 AI 呼叫的處理步驟與耗時")]
    [RequiresPermission("AGW.TRACE.READ", "檢視 AI 呼叫追蹤")]
    [ProducesResponseType(typeof(TraceDetail), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTrace(long id, CancellationToken cancellationToken = default) =>
        await insights.GetTraceAsync(id, cancellationToken).ConfigureAwait(false) is { } detail
            ? Ok(detail)
            : HandleResult(Result.Failure(Error.NotFound("AGW.TRACE_NOT_FOUND", "找不到此筆呼叫，可能已超過保留天數。")));

    /// <summary>閘道參數</summary>
    [HttpGet("settings")]
    [Function("GetAiGatewaySettings", "AI 閘道參數", Icon = "fa-solid fa-sliders", Order = 12, Description = "檢視 AI 閘道參數與設定檔預設值")]
    [RequiresPermission("AGW.SETTINGS.MANAGE", "管理 AI 閘道參數", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(GatewaySettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken = default) => Ok(await settings.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>儲存閘道參數（整組）；立即生效，其他執行個體於下次重新載入時生效</summary>
    [HttpPut("settings")]
    [Function("UpdateAiGatewaySettings", "修改 AI 閘道參數", Icon = "fa-solid fa-sliders", Order = 13, Description = "修改路由、斷路、提示防護、快取與保留天數")]
    [RequiresPermission("AGW.SETTINGS.MANAGE", "管理 AI 閘道參數", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(GatewaySettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateSettings([FromBody] GatewaySettingsSaveRequest request, CancellationToken cancellationToken = default) =>
        HandleResult(await settings.SaveAsync(request, CurrentUsername, cancellationToken).ConfigureAwait(false));

    /// <summary>預算清單與本月用量</summary>
    [HttpGet("budgets")]
    [Function("GetAiBudgets", "AI 預算清單", Icon = "fa-solid fa-wallet", Order = 3, Description = "檢視 AI 預算與本月用量")]
    [RequiresPermission("AGW.USAGE.READ", "檢視 AI 預算")]
    [ProducesResponseType(typeof(IReadOnlyList<BudgetDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBudgets(CancellationToken cancellationToken = default) => Ok(await budgets.ListAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>新增預算</summary>
    [HttpPost("budgets")]
    [Function("CreateAiBudget", "新增 AI 預算", Icon = "fa-solid fa-plus", Order = 4, Description = "新增實驗室、專案或模組的 AI 預算")]
    [RequiresPermission("AGW.BUDGET.MANAGE", "管理 AI 預算", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(BudgetDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateBudget([FromBody] BudgetSaveRequest request, CancellationToken cancellationToken = default)
    {
        var result = await budgets.CreateAsync(request, CurrentUsername, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : HandleResult(result);
    }

    /// <summary>修改預算</summary>
    [HttpPut("budgets/{id:guid}")]
    [Function("UpdateAiBudget", "修改 AI 預算", Icon = "fa-solid fa-pen", Order = 5, Description = "修改 AI 預算上限與處置方式")]
    [RequiresPermission("AGW.BUDGET.MANAGE", "管理 AI 預算", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(BudgetDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateBudget(Guid id, [FromBody] BudgetSaveRequest request, CancellationToken cancellationToken = default) =>
        HandleResult(await budgets.UpdateAsync(id, request, CurrentUsername, cancellationToken).ConfigureAwait(false));

    /// <summary>刪除預算（不影響用量紀錄）</summary>
    [HttpDelete("budgets/{id:guid}")]
    [Function("DeleteAiBudget", "刪除 AI 預算", Icon = "fa-solid fa-trash", Order = 6, Description = "刪除 AI 預算")]
    [RequiresPermission("AGW.BUDGET.MANAGE", "管理 AI 預算", ActionCategory.Administrative)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteBudget(Guid id, [FromQuery] string? rowVersion, CancellationToken cancellationToken = default)
    {
        var result = await budgets.DeleteAsync(id, rowVersion, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? NoContent() : HandleResult(result);
    }

    /// <summary>清除語意快取</summary>
    [HttpDelete("cache")]
    [Function("ClearAiCache", "清除 AI 快取", Icon = "fa-solid fa-eraser", Order = 7, Description = "清除本執行個體的語意快取")]
    [RequiresPermission("AGW.BUDGET.MANAGE", "清除 AI 快取", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(CacheClearDto), StatusCodes.Status200OK)]
    public IActionResult ClearCache()
    {
        var cleared = cache.Clear();
        logger.LogWarning("[AUDIT] 管理員 {Actor} 清除 AI 語意快取，共 {Count} 筆。", CurrentUsername, cleared);
        return Ok(new CacheClearDto(cleared));
    }

    /// <summary>清除超過保留天數的用量紀錄（供排程每日呼叫）</summary>
    [HttpPost("usage/purge")]
    [Function("PurgeAiUsage", "清除過期 AI 用量", Icon = "fa-solid fa-broom", Order = 8, Description = "清除超過保留天數的 AI 用量紀錄")]
    [RequiresSystemScope("agw.usage.purge", Description = "清除過期 AI 用量", AllowUsers = true)]
    [RequiresPermission("AGW.BUDGET.MANAGE", "清除過期 AI 用量", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(UsagePurgeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> PurgeUsage(CancellationToken cancellationToken = default) =>
        Ok(new UsagePurgeDto(await usage.PurgeAsync(cancellationToken).ConfigureAwait(false)));
}
