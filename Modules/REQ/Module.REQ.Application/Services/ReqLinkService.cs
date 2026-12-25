using SGS.Modules.REQ.Application.Contracts;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.REQ.Application.Services;

/// <summary>
/// 需求文件與 PMS 專案、QTN 商機的關聯：選項搜尋、名稱解析與關聯前檢查。一律經 Core 契約查詢，不直接參考其他外掛。
/// 只承認「呼叫者本人看得到」的對象（不因 REQ.DOC.ADMIN 放寬），看不到與不存在回相同訊息，避免探測（IDOR）。
/// 對方模組未安裝時選項為空，且略過關聯檢查（推送時另由 503 擋下）。
/// </summary>
public sealed class ReqLinkService(IMeetingProjectLookup projects, IRequirementOpportunityLookup opportunities)
{
    public const int MaxOptions = 50;
    private const int MaxKeyword = 100;

    public async Task<IReadOnlyList<LinkOptionDto>> SearchProjectsAsync(ReqCaller caller, string? keyword, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var rows = await projects.SearchAsync(caller.UserId, false, Normalize(keyword), MaxOptions, ct).ConfigureAwait(false);
        return rows.Select(ToOption).ToList();
    }

    public async Task<IReadOnlyList<LinkOptionDto>> SearchOpportunitiesAsync(ReqCaller caller, string? keyword, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var rows = await opportunities.SearchAsync(caller.UserId, Normalize(keyword), MaxOptions, ct).ConfigureAwait(false);
        return rows.Select(ToOption).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, LinkOptionDto>> ProjectsAsync(ReqCaller caller, IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var rows = await projects.GetManyAsync(caller.UserId, false, ids.Distinct().ToList(), ct).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Key, r => ToOption(r.Value));
    }

    public async Task<IReadOnlyDictionary<Guid, LinkOptionDto>> OpportunitiesAsync(ReqCaller caller, IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var rows = await opportunities.GetManyAsync(caller.UserId, ids.Distinct().ToList(), ct).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Key, r => ToOption(r.Value));
    }

    /// <summary>檢查要關聯或推送的對象是否可用；傳入 null 表示不檢查該項。通過時回傳 null。</summary>
    public async Task<ReqError?> ValidateAsync(ReqCaller caller, Guid? projectId, Guid? opportunityId, CancellationToken ct = default)
    {
        if (projectId is { } pid && projects.IsAvailable && !(await ProjectsAsync(caller, [pid], ct).ConfigureAwait(false)).ContainsKey(pid))
            return ReqError.Validation("PMS 專案不存在，或您不是該專案的成員。");
        if (opportunityId is { } oid && opportunities.IsAvailable && !(await OpportunitiesAsync(caller, [oid], ct).ConfigureAwait(false)).ContainsKey(oid))
            return ReqError.Validation("商機不存在，或您沒有檢視權限。");
        return null;
    }

    private static string? Normalize(string? keyword)
    {
        var k = keyword?.Trim();
        return string.IsNullOrEmpty(k) ? null : k.Length > MaxKeyword ? k[..MaxKeyword] : k;
    }

    private static LinkOptionDto ToOption(MeetingProjectInfo p) => new(p.Id, p.Code, p.Name);

    private static LinkOptionDto ToOption(RequirementOpportunityInfo o) =>
        new(o.Id, o.OpportunityNo, o.Title, o.HasQuotes ? $"{o.CustomerName}，已有報價" : o.CustomerName);
}
