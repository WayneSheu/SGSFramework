using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.PMS.Application.Contracts;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>
/// Core <see cref="IRequirementTaskWriteback"/> 的 PMS 實作（AI 需求分析 REQ 凍結基準 → 專案 WBS／甘特圖）。
/// <para>
/// 「雙層迴圈」：外層每個 Epic 建一個頂層摘要任務取得真實 Id；內層每張工單建為該 Epic 的子任務，並維護 TempId → 真實 TaskId 對照；
/// 最後依 <see cref="RequirementTicketItem.BlockedByTempIds"/> 建立完成後開始（FS）相依，並連動順延後繼任務。
/// 任務與相依一律經由 <see cref="GanttService"/> 建立，沿用甘特圖的全部規則（PM／Tech Lead、專案進行中、任務數與階層上限、循環相依偵測）。
/// </para>
/// <para>
/// 權限：專案不存在或呼叫者不是內部成員 → 404（防 IDOR，與甘特圖一致）；內部成員但非 PM／Tech Lead → 403；專案非進行中 → 409。
/// 冪等：任務說明帶 <c>[REQ:{基準識別碼}:{TempId}]</c> 標記，重送時先找標記，找到就沿用既有任務（AlreadyExisted），已存在的相依也不重建。
/// 工期：1 個故事點＝1 個工作天（經 <see cref="HolidayService"/> 讀取 CAL 工作日曆跳過週末與假日），開始日為基準起始日當天或之後第一個工作日。
/// 關聯式資料庫時整批包在同一交易內；個別任務或相依被甘特圖規則拒絕時記錄於結果，不讓整批失敗。
/// </para>
/// </summary>
public sealed partial class RequirementTaskWriteback(GanttService gantt, HolidayService holidays, PMSDbContext db) : IRequirementTaskWriteback
{
    public const int MinStoryPoints = 1;
    public const int MaxStoryPoints = 13;
    private const int MaxTitle = 200;
    private const int MaxDescription = 1000;
    private const int MaxTempId = 50;

    public bool IsAvailable => true;

    public static string MarkerPrefix(Guid baselineId) => $"[REQ:{baselineId:N}:";

    public static string Marker(Guid baselineId, string tempId) => $"{MarkerPrefix(baselineId)}{tempId}]";

    public async Task<IntegrationResult<RequirementTaskBatchResult>> WriteAsync(RequirementTaskRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var invalid = Validate(request);
        if (invalid is not null) return IntegrationResult<RequirementTaskBatchResult>.Failure(invalid, 400);

        // 權限先於冪等查詢：即使全部已存在，也不能讓無權者得知任務狀態（規則與 GanttService.LoadManageAsync 相同）
        var project = await db.Projects.AsNoTracking().Include(p => p.Members)
            .FirstOrDefaultAsync(p => p.Id == request.ProjectId, cancellationToken).ConfigureAwait(false);
        if (project is null) return IntegrationResult<RequirementTaskBatchResult>.Failure("專案不存在。", 404);

        var members = project.Members.Select(m => (m.UserId, m.RaciRole)).ToList();
        if (ProjectAccessPolicy.Evaluate(request.UserId, members) != ProjectAccessLevel.Internal)
            return IntegrationResult<RequirementTaskBatchResult>.Failure("專案不存在。", 404);
        if (!GanttRules.CanManage(request.UserId, members))
            return IntegrationResult<RequirementTaskBatchResult>.Failure("僅專案 PM 或 Tech Lead 可將需求基準寫入甘特圖。", 403);
        if (project.Status != ProjectStatus.Active)
            return IntegrationResult<RequirementTaskBatchResult>.Failure("專案已結案或作廢，不可再寫入工單。", 409);

        // 冪等：找出本基準已寫入過的任務（以標記比對，不依賴 REQ 端紀錄）
        var prefix = MarkerPrefix(request.BaselineId);
        var tagged = await db.ProjectTasks.AsNoTracking()
            .Where(t => t.ProjectId == request.ProjectId && !t.IsDeleted && t.Description != null && t.Description.Contains(prefix))
            .Select(t => new { t.Id, t.Description })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        Guid? FindExisting(string tempId)
        {
            var marker = Marker(request.BaselineId, tempId);
            return tagged.FirstOrDefault(t => t.Description is { } d && d.Contains(marker, StringComparison.Ordinal))?.Id;
        }

        var toCreate = request.Epics.Count(e => FindExisting(e.TempId) is null)
                       + request.Epics.SelectMany(e => e.Tickets).Count(t => FindExisting(t.TempId) is null);
        if (toCreate > 0)
        {
            var taskCount = await db.ProjectTasks.CountAsync(t => t.ProjectId == request.ProjectId && !t.IsDeleted, cancellationToken).ConfigureAwait(false);
            if (taskCount + toCreate > GanttRules.MaxTasksPerProject)
                return IntegrationResult<RequirementTaskBatchResult>.Failure(
                    $"寫入後任務數將超過每個專案 {GanttRules.MaxTasksPerProject} 個的上限（現有 {taskCount}，需新增 {toCreate}）。", 400);
        }

        var calendar = await holidays.LoadCalendarAsync(request.StartDate, request.StartDate.AddDays(120), cancellationToken).ConfigureAwait(false);

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        var results = new List<RequirementTaskResult>();
        var map = new Dictionary<string, Guid>(StringComparer.Ordinal);

        // ---------- 外層：Epic ----------
        foreach (var epic in request.Epics)
        {
            var epicResult = await EnsureTaskAsync(request, epic.TempId, epic.Title, BuildDescription(request, epic), null,
                EpicSchedule(calendar, request.StartDate, epic), FindExisting(epic.TempId), cancellationToken).ConfigureAwait(false);
            results.Add(epicResult);
            if (epicResult.TaskId is { } epicId) map[epic.TempId] = epicId;

            // ---------- 內層：Ticket ----------
            foreach (var ticket in epic.Tickets)
            {
                var existing = FindExisting(ticket.TempId);
                RequirementTaskResult ticketResult;
                if (existing is null && epicResult.TaskId is null)
                {
                    ticketResult = new RequirementTaskResult(ticket.TempId, null, false, $"所屬 Epic {epic.TempId} 建立失敗，無法建立工單。");
                }
                else
                {
                    ticketResult = await EnsureTaskAsync(request, ticket.TempId, ticket.Title, BuildDescription(request, ticket), epicResult.TaskId,
                        Schedule(calendar, request.StartDate, ticket.StoryPoints), existing, cancellationToken).ConfigureAwait(false);
                }

                results.Add(ticketResult);
                if (ticketResult.TaskId is { } ticketId) map[ticket.TempId] = ticketId;
            }
        }

        // ---------- 相依：BlockedBy（FS），已存在者略過 ----------
        var existingDeps = (await db.ProjectTaskDependencies.AsNoTracking().Where(d => d.ProjectId == request.ProjectId)
                .Select(d => new { d.PredecessorId, d.SuccessorId }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(d => (d.PredecessorId, d.SuccessorId)).ToHashSet();

        var created = 0;
        var dependencyErrors = new List<string>();
        foreach (var ticket in request.Epics.SelectMany(e => e.Tickets))
        {
            foreach (var blockedBy in ticket.BlockedByTempIds.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b.Trim()).Distinct(StringComparer.Ordinal))
            {
                if (!map.TryGetValue(ticket.TempId, out var successorId))
                {
                    dependencyErrors.Add($"{blockedBy} → {ticket.TempId}：工單 {ticket.TempId} 未成功建立。");
                    continue;
                }

                if (!map.TryGetValue(blockedBy, out var predecessorId))
                {
                    dependencyErrors.Add($"{blockedBy} → {ticket.TempId}：前置 {blockedBy} 不存在於本次基準或未成功建立。");
                    continue;
                }

                if (predecessorId == successorId)
                {
                    dependencyErrors.Add($"{blockedBy} → {ticket.TempId}：工單不可依賴自己。");
                    continue;
                }

                if (existingDeps.Contains((predecessorId, successorId))) continue;

                var added = await gantt.AddDependencyAsync(request.UserId, request.Actor, request.ProjectId,
                    new AddGanttDependencyRequest(predecessorId, successorId, 0, Cascade: true), cancellationToken).ConfigureAwait(false);
                if (added.Error is { } error)
                {
                    dependencyErrors.Add($"{blockedBy} → {ticket.TempId}：{error.Detail}");
                    continue;
                }

                existingDeps.Add((predecessorId, successorId));
                created++;
            }
        }

        if (transaction is not null) await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return IntegrationResult<RequirementTaskBatchResult>.Success(new RequirementTaskBatchResult(results, created, dependencyErrors));
    }

    private async Task<RequirementTaskResult> EnsureTaskAsync(
        RequirementTaskRequest request, string tempId, string title, string description, Guid? parentId,
        (DateOnly Start, DateOnly End) schedule, Guid? existing, CancellationToken ct)
    {
        if (existing is { } id) return new RequirementTaskResult(tempId, id, true, null);

        var created = await gantt.CreateTaskAsync(request.UserId, request.Actor, request.ProjectId,
            new CreateGanttTaskRequest(title.Trim(), description, parentId, schedule.Start, schedule.End, false, null, null), ct).ConfigureAwait(false);

        return created is { Error: null, Value.TaskId: { } taskId }
            ? new RequirementTaskResult(tempId, taskId, false, null)
            : new RequirementTaskResult(tempId, null, false, created.Error?.Detail ?? "建立任務失敗。");
    }

    // ---------- 驗證 ----------

    /// <summary>輸入驗證：任何一項不合格整批 400，不寫入任何資料。</summary>
    public static string? Validate(RequirementTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.ProjectId == Guid.Empty) return "請指定專案。";
        if (request.BaselineId == Guid.Empty) return "請指定需求基準。";
        if (request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.Actor)) return "缺少操作者身分。";
        if (request.StartDate == default) return "請指定開始日。";
        if (request.Epics is null || request.Epics.Count == 0) return "至少需要一個 Epic。";

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var epic in request.Epics)
        {
            var epicError = ValidateItem(epic.TempId, epic.Title, "Epic", seen);
            if (epicError is not null) return epicError;
            if (epic.Tickets is null) return $"Epic {epic.TempId} 的工單清單不可為空值。";

            foreach (var ticket in epic.Tickets)
            {
                var ticketError = ValidateItem(ticket.TempId, ticket.Title, "工單", seen);
                if (ticketError is not null) return ticketError;
                if (ticket.StoryPoints is < MinStoryPoints or > MaxStoryPoints)
                    return $"工單 {ticket.TempId} 的故事點須介於 {MinStoryPoints} 到 {MaxStoryPoints}。";
                if (ticket.BlockedByTempIds is null || ticket.RequirementItemCodes is null)
                    return $"工單 {ticket.TempId} 的前置依賴與需求條目清單不可為空值。";
            }
        }

        return null;
    }

    private static string? ValidateItem(string? tempId, string? title, string kind, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(tempId) || !TempIdPattern().IsMatch(tempId))
            return $"{kind}暫時識別碼須為 1～{MaxTempId} 個英數字、點、底線或連字號。";
        if (!seen.Add(tempId)) return $"暫時識別碼 {tempId} 重複。";
        if (string.IsNullOrWhiteSpace(title)) return $"{kind} {tempId} 的標題為必填。";
        if (title.Trim().Length > MaxTitle) return $"{kind} {tempId} 的標題不得超過 {MaxTitle} 字。";
        return null;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,50}$", RegexOptions.CultureInvariant)]
    private static partial Regex TempIdPattern();

    // ---------- 排程 ----------

    /// <summary>工單排程：開始日＝起始日當天或之後第一個工作日；工期＝故事點數個工作天（至少 1 天，含起訖日）。</summary>
    public static (DateOnly Start, DateOnly End) Schedule(WorkCalendar calendar, DateOnly startDate, int storyPoints)
    {
        ArgumentNullException.ThrowIfNull(calendar);

        var start = FirstWorkday(calendar, startDate);
        var end = calendar.AddWorkdays(start, Math.Max(storyPoints, MinStoryPoints) - 1);
        return (start, end);
    }

    /// <summary>Epic 為摘要任務，實際起迄由子任務彙總；這裡給的是建立時的初值（涵蓋最長的工單）。</summary>
    public static (DateOnly Start, DateOnly End) EpicSchedule(WorkCalendar calendar, DateOnly startDate, RequirementEpicItem epic)
    {
        ArgumentNullException.ThrowIfNull(epic);

        var start = FirstWorkday(calendar, startDate);
        var end = epic.Tickets.Count == 0 ? start : epic.Tickets.Max(t => Schedule(calendar, startDate, t.StoryPoints).End);
        return (start, end);
    }

    private static DateOnly FirstWorkday(WorkCalendar calendar, DateOnly date)
    {
        // 防護：日曆資料異常（整段都不是工作日）時最多往後找 60 天，找不到就用原日期
        for (var i = 0; i < 60; i++)
        {
            var candidate = date.AddDays(i);
            if (calendar.IsWorkday(candidate)) return candidate;
        }

        return date;
    }

    // ---------- 說明與冪等標記 ----------

    public static string BuildDescription(RequirementTaskRequest request, RequirementEpicItem epic)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(epic);

        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(epic.Description)) lines.Add(epic.Description.Trim());
        lines.Add(Source(request));
        return Finish(lines, Marker(request.BaselineId, epic.TempId));
    }

    public static string BuildDescription(RequirementTaskRequest request, RequirementTicketItem ticket)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(ticket);

        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(ticket.Description)) lines.Add(ticket.Description.Trim());
        lines.Add(string.Create(CultureInfo.InvariantCulture, $"軌道：{ticket.Track}；故事點：{ticket.StoryPoints}"));
        if (ticket.RequirementItemCodes.Count > 0) lines.Add($"需求條目：{string.Join("、", ticket.RequirementItemCodes)}");
        lines.Add(Source(request));
        return Finish(lines, Marker(request.BaselineId, ticket.TempId));
    }

    private static string Source(RequirementTaskRequest request)
    {
        var sha = request.BaselineSha256 is { Length: > 12 } s ? s[..12] : request.BaselineSha256;
        return string.Create(CultureInfo.InvariantCulture, $"來源需求基準：{request.DocumentNo} v{request.BaselineVersion}（SHA-256 {sha}…）");
    }

    /// <summary>任務說明上限 1000 字：標記必須保留在最後（冪等依賴它），超過時截斷前面的內容。</summary>
    private static string Finish(List<string> lines, string marker)
    {
        lines.Add(marker);
        var text = string.Join('\n', lines);
        if (text.Length <= MaxDescription) return text;
        return text[..(MaxDescription - marker.Length - 2)] + "…\n" + marker;
    }
}
