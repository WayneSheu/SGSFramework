using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.HLT.Application.Services;
using SGS.Modules.HLT.Infrastructure.Dbcontexts;
using SGSFramework.Core.Abstractions.Attributes;

namespace SGS.Modules.HLT.Controllers.V1;

/// <summary>探針目前狀態</summary>
public sealed record ProbeStateDto(string ProbeName, string Status, int ConsecutiveFailures, bool AlertSent,
    DateTimeOffset LastChangedAtUtc, DateTimeOffset LastCheckedAtUtc, string? LastMessage);

/// <summary>探針歷史紀錄</summary>
public sealed record ProbeResultDto(long Id, string ProbeName, string Status, int DurationMs, string? Message, DateTimeOffset CheckedAtUtc);

/// <summary>歷史查詢條件（POST search，Request Body 傳遞）</summary>
public sealed record ProbeHistoryQuery(string? ProbeName, DateTimeOffset? FromUtc, DateTimeOffset? ToUtc,
    int? MinStatus, int Page = 1, int PageSize = 50);

public sealed record ProbeHistoryPage(int Total, int Page, int PageSize, IReadOnlyList<ProbeResultDto> Items);

public sealed record HealthRunDto(IReadOnlyList<ProbeRunResultDto> Results);

public sealed record HealthPurgeDto(int PurgedRecords);

public sealed record ProbeRunResultDto(string Name, string Status, int DurationMs, string? Message);

/// <summary>
/// 健康監控：檢視探針目前狀態與歷史、立即執行全部探針（供排程以系統帳號 scope: health.run 呼叫，亦開放具權限的管理者手動執行）。
/// 匿名的 liveness / readiness 端點位於 Host（/health/live、/health/ready、/health/startup），與本控制器無關。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/health")]
[ControllerTitle("狀態與歷史", Icon = "fa-solid fa-heart-pulse", Order = 27, Description = "系統健康探針狀態、歷史趨勢與立即檢查")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class HealthController(HLTDbContext db, IHealthProbeRunner runner) : ControllerBase
{
    private static string Name(int s) => s switch { 0 => "Healthy", 1 => "Degraded", _ => "Unhealthy" };

    /// <summary>各探針目前狀態</summary>
    [HttpGet("status")]
    [Function("GetHealthStatus", "健康狀態", Icon = "fa-solid fa-heart-pulse", Order = 1, Description = "檢視各探針目前狀態與連續失敗次數", IsMenu = true, Path = "/sgs.modules.hlt/health")]
    [RequiresPermission("HLT.HEALTH.READ", "檢視健康狀態")]
    [ProducesResponseType(typeof(IReadOnlyList<ProbeStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStatus(CancellationToken cancellationToken = default)
    {
        var rows = await db.ProbeStates.AsNoTracking().OrderBy(s => s.ProbeName).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Ok(rows.Select(s => new ProbeStateDto(s.ProbeName, Name(s.Status), s.ConsecutiveFailures, s.AlertSent,
            s.LastChangedAtUtc, s.LastCheckedAtUtc, s.LastMessage)).ToList());
    }

    /// <summary>歷史查詢（分頁）</summary>
    [HttpPost("history/search")]
    [Function("SearchHealthHistory", "健康歷史", Icon = "fa-solid fa-chart-line", Order = 2, Description = "依探針與時間範圍查詢健康檢查歷史")]
    [RequiresPermission("HLT.HEALTH.READ", "檢視健康歷史")]
    [ProducesResponseType(typeof(ProbeHistoryPage), StatusCodes.Status200OK)]
    public async Task<IActionResult> SearchHistory([FromBody] ProbeHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 200);

        var q = db.ProbeResults.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.ProbeName)) q = q.Where(r => r.ProbeName == query.ProbeName);
        if (query.FromUtc is { } from) q = q.Where(r => r.CheckedAtUtc >= from);
        if (query.ToUtc is { } to) q = q.Where(r => r.CheckedAtUtc <= to);
        if (query.MinStatus is { } min) q = q.Where(r => r.Status >= min);

        var total = await q.CountAsync(cancellationToken).ConfigureAwait(false);
        var rows = await q.OrderByDescending(r => r.CheckedAtUtc).Skip((page - 1) * size).Take(size)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return Ok(new ProbeHistoryPage(total, page, size,
            rows.Select(r => new ProbeResultDto(r.Id, r.ProbeName, Name(r.Status), r.DurationMs, r.Message, r.CheckedAtUtc)).ToList()));
    }

    /// <summary>立即執行全部探針，寫入歷史並於狀態轉換時告警</summary>
    [HttpPost("run")]
    [Function("RunHealthProbes", "立即檢查", Icon = "fa-solid fa-play", Order = 3, Description = "立即執行全部健康探針並記錄結果")]
    [RequiresSystemScope("health.run", Description = "執行健康探針", AllowUsers = true)]
    [RequiresPermission("HLT.HEALTH.MANAGE", "執行健康探針")]
    [ProducesResponseType(typeof(HealthRunDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Run(CancellationToken cancellationToken = default)
    {
        var results = await runner.RunAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new HealthRunDto(results.Select(r => new ProbeRunResultDto(r.Name, Name(r.Status), r.DurationMs, r.Message)).ToList()));
    }

    /// <summary>清除超過保留天數的健康歷史（供排程每日呼叫）</summary>
    [HttpPost("purge")]
    [Function("PurgeHealthHistory", "清除過期歷史", Icon = "fa-solid fa-broom", Order = 4, Description = "清除超過保留天數的健康檢查歷史")]
    [RequiresSystemScope("health.purge", Description = "清除健康歷史", AllowUsers = true)]
    [RequiresPermission("HLT.HEALTH.MANAGE", "清除健康歷史")]
    [ProducesResponseType(typeof(HealthPurgeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Purge(CancellationToken cancellationToken = default)
    {
        var purged = await runner.PurgeExpiredAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new HealthPurgeDto(purged));
    }
}
