using Microsoft.EntityFrameworkCore;
using SGS.Modules.PMS.Application.Contracts;
using SGS.Modules.PMS.Application.Rules;
using SGS.Modules.PMS.Infrastructure.Dbcontexts;
using SGS.Modules.PMS.Infrastructure.Entities;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.PMS.Application.Services;

/// <summary>
/// Core <see cref="IChangeRequestIntake"/> 的 PMS 實作（AI 需求分析 REQ 範疇蔓延偵測 → 需求變更單 FORM-CR-01）。
/// <para>
/// 一律經由 <see cref="ChangeRequestService.CreateAsync"/> 建立，沿用 CR 的建立規則與單號流水號（專案代號-CR-流水號）：
/// 只有專案 PM 可建立、專案須進行中；建立後為初始狀態「已受理（Received）」，影響評估期限依工作日曆計算。
/// 客戶提出者建為客戶 CR（<see cref="CrKind.Customer"/>），其餘為內部 CR。
/// </para>
/// <para>
/// 權限：專案不存在或呼叫者不是內部成員 → 404（防 IDOR）；內部成員但非 PM → 403。
/// 冪等：需求描述帶 <c>[REQ-FINDING:{發現識別碼}]</c> 標記；同專案已有此標記的 CR 時直接回傳（AlreadyExisted），不重複建單。
/// 基準變更改用 <c>[REQ-BASELINE:{基準識別碼}]</c>，且已取消的 CR 不算既有，可重新開立。
/// </para>
/// </summary>
public sealed class ChangeRequestIntake(ChangeRequestService changeRequests, PMSDbContext db) : IChangeRequestIntake
{
    private const int MaxTitle = 200;

    public bool IsAvailable => true;

    public static string Marker(Guid findingId) => $"[REQ-FINDING:{findingId:N}]";

    public static string BaselineMarker(Guid baselineId) => $"[REQ-BASELINE:{baselineId:N}]";

    private static string MarkerFor(ChangeRequestOrigin origin, Guid key) =>
        origin == ChangeRequestOrigin.BaselineChange ? BaselineMarker(key) : Marker(key);

    public async Task<ChangeRequestState?> GetStateAsync(Guid projectId, Guid changeRequestId, CancellationToken cancellationToken = default)
    {
        var row = await db.ChangeRequests.AsNoTracking()
            .Where(c => c.Id == changeRequestId && c.ProjectId == projectId)
            .Select(c => new { c.Id, c.CrNo, c.Status })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null) return null;
        var (outcome, name) = row.Status switch
        {
            CrStatus.Approved => (ChangeRequestOutcome.Approved, "已核准"),
            CrStatus.Rejected => (ChangeRequestOutcome.Rejected, "已駁回"),
            CrStatus.Deferred => (ChangeRequestOutcome.Deferred, "暫緩"),
            CrStatus.Cancelled => (ChangeRequestOutcome.Cancelled, "已取消"),
            CrStatus.PendingDecision => (ChangeRequestOutcome.InProgress, "待決策"),
            CrStatus.PendingSign => (ChangeRequestOutcome.InProgress, "待簽核"),
            _ => (ChangeRequestOutcome.InProgress, "已受理")
        };
        return new ChangeRequestState(row.Id, row.CrNo, outcome, name);
    }

    public async Task<IntegrationResult<ChangeRequestIntakeResult>> CreateAsync(ChangeRequestIntakeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.ProjectId == Guid.Empty || request.FindingId == Guid.Empty)
            return IntegrationResult<ChangeRequestIntakeResult>.Failure("請指定專案與變更來源。", 400);
        if (request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.Actor))
            return IntegrationResult<ChangeRequestIntakeResult>.Failure("缺少操作者身分。", 400);
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > MaxTitle)
            return IntegrationResult<ChangeRequestIntakeResult>.Failure($"標題為必填且不得超過 {MaxTitle} 字。", 400);
        if (string.IsNullOrWhiteSpace(request.Description))
            return IntegrationResult<ChangeRequestIntakeResult>.Failure("需求描述為必填。", 400);

        // 權限先於冪等查詢，避免無權者藉由回應得知 CR 是否存在（規則與 ChangeRequestService.CreateAsync 相同）
        var project = await db.Projects.AsNoTracking().Include(p => p.Members)
            .FirstOrDefaultAsync(p => p.Id == request.ProjectId, cancellationToken).ConfigureAwait(false);
        if (project is null) return IntegrationResult<ChangeRequestIntakeResult>.Failure("專案不存在。", 404);

        var members = project.Members.Select(m => (m.UserId, m.RaciRole)).ToList();
        if (ProjectAccessPolicy.Evaluate(request.UserId, members) != ProjectAccessLevel.Internal)
            return IntegrationResult<ChangeRequestIntakeResult>.Failure("專案不存在。", 404);
        if (!ProjectAccessPolicy.IsPm(request.UserId, members))
            return IntegrationResult<ChangeRequestIntakeResult>.Failure("僅專案 PM 可建立 CR（SOP 4.1：新需求一律由 PM 建立 CR 單）。", 403);

        var marker = MarkerFor(request.Origin, request.FindingId);
        var ignoreCancelled = request.Origin == ChangeRequestOrigin.BaselineChange;
        var existing = await db.ChangeRequests.AsNoTracking()
            .Where(c => c.ProjectId == request.ProjectId && c.Description.Contains(marker)
                        && (!ignoreCancelled || c.Status != CrStatus.Cancelled))
            .Select(c => new { c.Id, c.CrNo })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (existing is not null)
            return IntegrationResult<ChangeRequestIntakeResult>.Success(new ChangeRequestIntakeResult(existing.Id, existing.CrNo, true));

        var created = await changeRequests.CreateAsync(request.UserId, request.Actor,
            new CreateCrRequest(request.ProjectId, request.CustomerInitiated ? CrKind.Customer : CrKind.Internal,
                request.Title.Trim(), BuildDescription(request.Description, marker)), cancellationToken).ConfigureAwait(false);

        return created is { Error: null, Value: { } cr }
            ? IntegrationResult<ChangeRequestIntakeResult>.Success(new ChangeRequestIntakeResult(cr.Id, cr.CrNo, false))
            : IntegrationResult<ChangeRequestIntakeResult>.Failure(created.Error?.Detail ?? "建立 CR 失敗。", created.Error?.Status ?? 500);
    }

    /// <summary>需求描述＝REQ 提供的內容（含凍結基準條款與 SHA-256），最後一行為冪等標記。</summary>
    public static string BuildDescription(string description, string marker)
    {
        ArgumentNullException.ThrowIfNull(description);
        return $"{description.Trim()}\n\n{marker}";
    }
}
