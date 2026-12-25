using Microsoft.EntityFrameworkCore;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Infrastructure.Dbcontexts;
using SGS.Modules.WFL.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.WFL.Application.Services;

public sealed record ReportProcessRow(Guid Id, ProcessStatus Status, DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc, int ResubmitCount);

public sealed record ReportStepRow(
    Guid Id, string DefinitionKey, string NodeId, string StepName, StepStatus Status, DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc);

public sealed record ReportTaskRow(
    Guid StepId, string AssigneeUserId, string? AssigneeName, TaskAction Action, DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc, DateTimeOffset? DueAtUtc);

/// <summary>流程績效計算（純函式，不做 I/O）：時間一律以日曆小時計；百分位數採最近等級法（nearest-rank）。</summary>
public static class WorkflowReportCalculator
{
    public static double Percentile(IReadOnlyList<double> sortedAscending, double percentile)
    {
        if (sortedAscending.Count == 0) return 0;
        var rank = (int)Math.Ceiling(percentile / 100d * sortedAscending.Count);
        return sortedAscending[Math.Clamp(rank, 1, sortedAscending.Count) - 1];
    }

    private static double Rate(int part, int total) => total == 0 ? 0 : Math.Round(part / (double)total, 4);

    private static double Round(double value) => Math.Round(value, 2);

    private static (double Avg, double P90) Stats(IEnumerable<double> hours)
    {
        var sorted = hours.OrderBy(h => h).ToList();
        return sorted.Count == 0 ? (0, 0) : (Round(sorted.Average()), Round(Percentile(sorted, 90)));
    }

    /// <summary>逾時：有期限且（已完成時晚於期限，或仍待辦且現在已超過期限）</summary>
    private static bool IsOverdue(ReportTaskRow t, DateTimeOffset now) =>
        t.DueAtUtc is { } due && (t.CompletedAtUtc ?? now) > due;

    private static bool HasOutcome(TaskAction a) => a is TaskAction.Approved or TaskAction.Rejected or TaskAction.Returned;

    public static ReportSummaryDto Summarize(IReadOnlyList<ReportProcessRow> processes, IReadOnlyList<ReportStepRow> steps, IReadOnlyList<ReportTaskRow> tasks, DateTimeOffset now)
    {
        var done = processes.Where(p => p.CompletedAtUtc is not null && p.Status is ProcessStatus.Approved or ProcessStatus.Rejected)
            .Select(p => (p.CompletedAtUtc!.Value - p.CreatedAtUtc).TotalHours);
        var (avg, p90) = Stats(done);

        var decidedSteps = steps.Where(s => s.Status is StepStatus.Approved or StepStatus.Rejected or StepStatus.Returned).ToList();
        var timed = tasks.Where(t => t.DueAtUtc is not null && (HasOutcome(t.Action) || t.Action == TaskAction.Pending)).ToList();
        var pending = tasks.Where(t => t.Action == TaskAction.Pending).ToList();

        return new ReportSummaryDto(
            processes.Count,
            processes.Count(p => p.Status == ProcessStatus.Running),
            processes.Count(p => p.Status == ProcessStatus.Approved),
            processes.Count(p => p.Status == ProcessStatus.Rejected),
            processes.Count(p => p.Status == ProcessStatus.Withdrawn),
            avg, p90,
            Rate(decidedSteps.Count(s => s.Status == StepStatus.Returned), decidedSteps.Count),
            Rate(processes.Count(p => p.ResubmitCount > 0), processes.Count),
            Rate(timed.Count(t => IsOverdue(t, now)), timed.Count),
            pending.Count,
            pending.Count(t => IsOverdue(t, now)));
    }

    public static IReadOnlyList<ReportStepStatDto> ByStep(IReadOnlyList<ReportStepRow> steps, IReadOnlyList<ReportTaskRow> tasks, DateTimeOffset now)
    {
        var tasksByStep = tasks.ToLookup(t => t.StepId);
        return steps.GroupBy(s => (s.DefinitionKey, s.NodeId))
            .Select(g =>
            {
                var closed = g.Where(s => s.CompletedAtUtc is not null && s.Status is StepStatus.Approved or StepStatus.Rejected or StepStatus.Returned).ToList();
                var (avg, p90) = Stats(closed.Select(s => (s.CompletedAtUtc!.Value - s.CreatedAtUtc).TotalHours));
                var timed = g.SelectMany(s => tasksByStep[s.Id]).Where(t => t.DueAtUtc is not null && (HasOutcome(t.Action) || t.Action == TaskAction.Pending)).ToList();
                return new ReportStepStatDto(
                    g.Key.DefinitionKey, g.Key.NodeId, g.OrderByDescending(s => s.CreatedAtUtc).First().StepName, g.Count(), avg, p90,
                    Rate(closed.Count(s => s.Status == StepStatus.Returned), closed.Count),
                    Rate(closed.Count(s => s.Status == StepStatus.Rejected), closed.Count),
                    Rate(timed.Count(t => IsOverdue(t, now)), timed.Count));
            })
            .OrderByDescending(s => s.AvgHours).ThenBy(s => s.DefinitionKey).ThenBy(s => s.NodeId)
            .ToList();
    }

    /// <summary>簽核人績效（瓶頸排行）：平均處理時間由長到短，取前 N 位；僅計實際處理或仍待辦者</summary>
    public static IReadOnlyList<ReportAssigneeStatDto> ByAssignee(IReadOnlyList<ReportTaskRow> tasks, DateTimeOffset now, int top = 10) =>
        tasks.Where(t => HasOutcome(t.Action) || t.Action == TaskAction.Pending)
            .GroupBy(t => t.AssigneeUserId, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var handled = g.Where(t => HasOutcome(t.Action) && t.CompletedAtUtc is not null).ToList();
                var (avg, p90) = Stats(handled.Select(t => (t.CompletedAtUtc!.Value - t.CreatedAtUtc).TotalHours));
                var timed = g.Where(t => t.DueAtUtc is not null).ToList();
                return new ReportAssigneeStatDto(
                    g.Key, g.Select(t => t.AssigneeName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
                    handled.Count, avg, p90, Rate(timed.Count(t => IsOverdue(t, now)), timed.Count), g.Count(t => t.Action == TaskAction.Pending));
            })
            .OrderByDescending(a => a.AvgHours).ThenByDescending(a => a.PendingCount).ThenBy(a => a.UserId, StringComparer.Ordinal)
            .Take(Math.Clamp(top, 1, 50))
            .ToList();
}

/// <summary>流程績效報表（唯讀、AsNoTracking 投影；期間上限 366 天，資料量上限保護）</summary>
public sealed class WorkflowReportService(WFLDbContext db, TimeProvider clock)
{
    public const int MaxDays = 366;
    public const int MaxRows = 50_000;

    public async Task<Result<WorkflowReportDto>> BuildAsync(WorkflowReportRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        var to = request.To ?? now;
        var from = request.From ?? to.AddDays(-30);
        if (from >= to) return Result.Failure<WorkflowReportDto>(Error.Validation("WFL.REPORT_RANGE", "起始時間必須早於結束時間。"));
        if ((to - from).TotalDays > MaxDays) return Result.Failure<WorkflowReportDto>(Error.Validation("WFL.REPORT_RANGE", $"查詢期間不可超過 {MaxDays} 天。"));

        var pq = db.Processes.AsNoTracking().Where(p => p.CreatedAtUtc >= from && p.CreatedAtUtc < to);
        if (!string.IsNullOrWhiteSpace(request.BusinessModule)) pq = pq.Where(p => p.BusinessModule == request.BusinessModule);
        if (!string.IsNullOrWhiteSpace(request.DefinitionKey)) pq = pq.Where(p => p.DefinitionKey == request.DefinitionKey);

        var processes = await pq.OrderBy(p => p.CreatedAtUtc).Take(MaxRows)
            .Select(p => new { p.Id, p.DefinitionKey, p.Status, p.CreatedAtUtc, p.CompletedAtUtc, p.ResubmitCount })
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = processes.Select(p => p.Id).ToList();
        var keyById = processes.ToDictionary(p => p.Id, p => p.DefinitionKey);

        var steps = ids.Count == 0 ? [] : await db.Steps.AsNoTracking().Where(s => ids.Contains(s.ProcessId))
            .Select(s => new { s.Id, s.ProcessId, s.NodeId, s.StepName, s.Status, s.CreatedAtUtc, s.CompletedAtUtc })
            .ToListAsync(ct).ConfigureAwait(false);
        var tasks = ids.Count == 0 ? [] : await db.Tasks.AsNoTracking().Where(t => ids.Contains(t.ProcessId))
            .Select(t => new ReportTaskRow(t.StepId, t.AssigneeUserId, t.AssigneeName, t.Action, t.CreatedAtUtc, t.CompletedAtUtc, t.DueAtUtc))
            .ToListAsync(ct).ConfigureAwait(false);

        var processRows = processes.Select(p => new ReportProcessRow(p.Id, p.Status, p.CreatedAtUtc, p.CompletedAtUtc, p.ResubmitCount)).ToList();
        var stepRows = steps.Select(s => new ReportStepRow(s.Id, keyById[s.ProcessId], s.NodeId, s.StepName, s.Status, s.CreatedAtUtc, s.CompletedAtUtc)).ToList();

        return new WorkflowReportDto(
            from, to,
            WorkflowReportCalculator.Summarize(processRows, stepRows, tasks, now),
            WorkflowReportCalculator.ByStep(stepRows, tasks, now),
            WorkflowReportCalculator.ByAssignee(tasks, now));
    }
}
