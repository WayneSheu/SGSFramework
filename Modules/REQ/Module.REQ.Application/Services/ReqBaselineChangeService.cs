using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Rules;
using SGS.Modules.REQ.Infrastructure.Dbcontexts;
using SGS.Modules.REQ.Infrastructure.Entities;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>生效基準與先前推送版本的比對結果。</summary>
public sealed record BaselineComparison(RequirementBaseline From, BaselineDiff Diff);

/// <summary>
/// 基準變更控管：先前版本已推送到專案時，新版須經核准的 PMS 變更單才能推送工單，且只處理差異條目。
/// 變更單的對應存於 Pushes（<see cref="PushTarget.PmsChangeRequest"/>），狀態一律即時向 PMS 查詢。
/// 呼叫端（<see cref="ReqDownstreamService"/>）負責文件權限與專案可見性檢查。
/// </summary>
public sealed class ReqBaselineChangeService(
    REQDbContext db,
    IChangeRequestIntake changeRequests,
    ReqAuditWriter audit,
    TimeProvider clock)
{
    /// <summary>與最近一次成功（或部分成功）推送到該專案的「其他版本」比對；沒有則回傳 null（首次推送）。</summary>
    public async Task<BaselineComparison?> CompareAsync(RequirementBaseline current, Guid? projectId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (projectId is not { } pid) return null;
        // 排除目前版本：部分成功後補推時，仍須與前一版比對
        var from = await (from p in db.Pushes.AsNoTracking()
                          join b in db.Baselines.AsNoTracking() on p.BaselineId equals b.Id
                          where b.RequirementDocId == current.RequirementDocId && b.Id != current.Id && p.TargetId == pid
                                && p.Target == PushTarget.PmsTasks && (p.Status == PushStatus.Succeeded || p.Status == PushStatus.Partial)
                          orderby p.RequestedAtUtc descending
                          select b).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return from is null ? null : new BaselineComparison(from, BaselineDiffRules.Compare(from.CanonicalPayloadJson, current.CanonicalPayloadJson));
    }

    /// <summary>已有先前版本時，回傳不能推送的原因；變更單已核准則回傳 null。</summary>
    public async Task<string?> GetBlockReasonAsync(RequirementBaseline current, Guid projectId, CancellationToken ct) =>
        BlockReason(await FindChangeRequestAsync(current.Id, projectId, ct).ConfigureAwait(false));

    public async Task<BaselineChangeDto> DescribeAsync(RequirementBaseline current, Guid? projectId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (projectId is not { } pid || await CompareAsync(current, pid, ct).ConfigureAwait(false) is not { } comparison)
            return new BaselineChangeDto(projectId, null, null, current.Id, current.BaselineVersion, BaselineDiff.Empty, [], null, true, null);
        var cr = await FindChangeRequestAsync(current.Id, pid, ct).ConfigureAwait(false);
        var reason = BlockReason(cr);
        return new BaselineChangeDto(pid, comparison.From.Id, comparison.From.BaselineVersion, current.Id, current.BaselineVersion, comparison.Diff,
            await AffectedTicketsAsync(current, pid, comparison.Diff, ct).ConfigureAwait(false), cr, reason is null, reason);
    }

    public async Task<ReqResult<BaselineChangeDto>> OpenAsync(ReqCaller caller, RequirementDocument doc, RequirementBaseline current, Guid projectId,
        bool customerInitiated, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(doc);
        if (!changeRequests.IsAvailable) return ReqError.Unavailable("專案管理模組（PMS）未安裝，無法開立變更單。", "REQ.PMS_UNAVAILABLE");
        if (await CompareAsync(current, projectId, ct).ConfigureAwait(false) is not { } comparison)
            return ReqError.Conflict("REQ.NO_PREVIOUS_PUSH", "此專案沒有先前版本的推送紀錄，屬於首次推送，不需要變更單。");
        var existing = await FindChangeRequestAsync(current.Id, projectId, ct).ConfigureAwait(false);
        if (existing is { Outcome: not null and not ChangeRequestOutcome.Cancelled })
            return ReqResult<BaselineChangeDto>.Success(await DescribeAsync(current, projectId, ct).ConfigureAwait(false));

        var from = comparison.From;
        var title = $"[基準變更] {doc.DocumentNo} v{from.BaselineVersion} → v{current.BaselineVersion} {doc.Title}";
        var result = await changeRequests.CreateAsync(new ChangeRequestIntakeRequest(projectId, current.Id, Truncate(title, 200),
            BaselineDiffRules.Describe(doc.DocumentNo, from.BaselineVersion, from.Sha256Hash, current.BaselineVersion, current.Sha256Hash, comparison.Diff),
            customerInitiated, caller.UserId, caller.Name, ChangeRequestOrigin.BaselineChange), ct).ConfigureAwait(false);
        if (result.Value is not { } cr)
            return new ReqError("REQ.CR_FAILED", result.StatusCode, "Change Request Failed", result.Error ?? "PMS 無法開立變更單。");

        var now = clock.GetUtcNow();
        db.Pushes.Add(new RequirementPush
        {
            Id = Guid.NewGuid(), BaselineId = current.Id, Target = PushTarget.PmsChangeRequest, TargetId = projectId, Status = PushStatus.Succeeded,
            PayloadJson = JsonSerializer.Serialize(new { from_baseline_id = from.Id, customer_initiated = customerInitiated }, ReqJson.Options),
            ResultJson = JsonSerializer.Serialize(cr, ReqJson.Options), Attempts = 1,
            RequestedByUserId = caller.UserId, RequestedBy = Truncate(caller.Name, 256), RequestedAtUtc = now, CompletedAtUtc = now
        });
        audit.Add(doc.Id, RequirementAuditAction.CrAmend, caller.Name, caller.TraceId, beforeHash: from.Sha256Hash, afterHash: current.Sha256Hash,
            detail: new { op = "baseline_cr", cr_id = cr.ChangeRequestId, cr_no = cr.CrNo, project_id = projectId, already_existed = cr.AlreadyExisted });
        // PMS 已建立變更單：即使用戶端中斷也要留下對應紀錄
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return ReqResult<BaselineChangeDto>.Success(await DescribeAsync(current, projectId, ct).ConfigureAwait(false));
    }

    /// <summary>讀取變更單建立結果；不是變更單或內容損毀時回傳 null。</summary>
    internal static ChangeRequestIntakeResult? ReadResult(RequirementPush push) =>
        push.Target == PushTarget.PmsChangeRequest ? TryRead<ChangeRequestIntakeResult>(push.ResultJson) : null;

    private async Task<BaselineChangeRequestDto?> FindChangeRequestAsync(Guid baselineId, Guid projectId, CancellationToken ct)
    {
        var push = await db.Pushes.AsNoTracking()
            .Where(p => p.BaselineId == baselineId && p.TargetId == projectId && p.Target == PushTarget.PmsChangeRequest)
            .OrderByDescending(p => p.RequestedAtUtc).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (push is null || ReadResult(push) is not { } created) return null;
        var state = await changeRequests.GetStateAsync(projectId, created.ChangeRequestId, ct).ConfigureAwait(false);
        return new BaselineChangeRequestDto(created.ChangeRequestId, state?.CrNo ?? created.CrNo, state?.Outcome, state?.StatusName ?? "查無此單");
    }

    private static string? BlockReason(BaselineChangeRequestDto? cr) => cr switch
    {
        null => "先前版本已推送至此專案，請先開立變更單並完成核准。",
        { Outcome: ChangeRequestOutcome.Approved } => null,
        { Outcome: ChangeRequestOutcome.Rejected } => $"變更單 {cr.CrNo} 已駁回，不能推送此版基準。請重新開啟需求並修改後再次會簽。",
        { Outcome: ChangeRequestOutcome.Deferred } => $"變更單 {cr.CrNo} 已暫緩，恢復並核准後才能推送。",
        { Outcome: ChangeRequestOutcome.Cancelled } => $"變更單 {cr.CrNo} 已取消，請重新開立。",
        { Outcome: null } => $"在 PMS 找不到變更單 {cr.CrNo}，請重新開立。",
        _ => $"變更單 {cr.CrNo} 尚未核准（{cr.StatusName}）。"
    };

    /// <summary>由先前成功推送的內容，找出對應「刪除或移出範圍」條目的既有工單。</summary>
    private async Task<IReadOnlyList<AffectedTicketDto>> AffectedTicketsAsync(RequirementBaseline current, Guid projectId, BaselineDiff diff, CancellationToken ct)
    {
        var codes = diff.Items.Where(i => i.LeavesScope).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        if (codes.Count == 0) return [];
        var pushes = await (from p in db.Pushes.AsNoTracking()
                            join b in db.Baselines.AsNoTracking() on p.BaselineId equals b.Id
                            where b.RequirementDocId == current.RequirementDocId && b.Id != current.Id && p.TargetId == projectId
                                  && p.Target == PushTarget.PmsTasks && (p.Status == PushStatus.Succeeded || p.Status == PushStatus.Partial)
                            orderby p.RequestedAtUtc
                            select new { p.PayloadJson, p.ResultJson }).ToListAsync(ct).ConfigureAwait(false);
        var tickets = new Dictionary<Guid, AffectedTicketDto>(); // 重複推送會得到相同的工單 Id
        foreach (var push in pushes)
        {
            if (TryRead<RequirementTaskRequest>(push.PayloadJson) is not { } request || TryRead<RequirementTaskBatchResult>(push.ResultJson) is not { } result) continue;
            var ids = result.Tasks.Where(t => t.TaskId is not null).GroupBy(t => t.TempId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().TaskId, StringComparer.Ordinal);
            foreach (var t in request.Epics.SelectMany(e => e.Tickets))
            {
                var hit = t.RequirementItemCodes.Where(codes.Contains).ToList();
                if (hit.Count > 0 && ids.GetValueOrDefault(t.TempId) is { } taskId) tickets[taskId] = new AffectedTicketDto(taskId, t.Title, hit);
            }
        }
        return tickets.Values.ToList();
    }

    private static T? TryRead<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, ReqJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
