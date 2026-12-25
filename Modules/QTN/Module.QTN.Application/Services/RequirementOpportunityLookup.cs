using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.QTN.Infrastructure.Entities;
using SGSFramework.Core.ProjectContracts;

namespace SGS.Modules.QTN.Application.Services;

/// <summary>
/// Core 契約 <see cref="IRequirementOpportunityLookup"/> 的 QTN 實作（REQ 需求文件 → 商機）。
/// 可見範圍沿用 <see cref="QtnAccess.VisibleOpportunitiesAsync"/>；搜尋再限縮為「本人是業務且商機進行中」，
/// 與 <see cref="QuoteService.CreateFromRequirementAsync"/> 的建立條件一致，避免選了才被拒絕。
/// </summary>
public sealed class RequirementOpportunityLookup(QtnAccess access) : IRequirementOpportunityLookup
{
    private const int MaxIds = 200;

    private static readonly Expression<Func<Opportunity, RequirementOpportunityInfo>> Projection = o =>
        new RequirementOpportunityInfo(o.Id, o.OpportunityNo, o.Title, o.Customer == null ? string.Empty : o.Customer.Name, o.Quotes.Any());

    public bool IsAvailable => true;

    public async Task<IReadOnlyList<RequirementOpportunityInfo>> SearchAsync(Guid userId, string? keyword, int max, CancellationToken cancellationToken = default)
    {
        var query = (await access.VisibleOpportunitiesAsync(userId, cancellationToken).ConfigureAwait(false))
            .Where(o => o.Status == OpportunityStatus.Open && o.Members.Any(m => m.UserId == userId && m.Role == OpportunityRole.Sales));
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var term = keyword.Trim();
            query = query.Where(o => o.OpportunityNo.Contains(term) || o.Title.Contains(term) || (o.Customer != null && o.Customer.Name.Contains(term)));
        }

        return await query.OrderByDescending(o => o.UpdatedAtUtc ?? o.CreatedAtUtc).ThenBy(o => o.Id).Take(Math.Clamp(max, 1, 50))
            .Select(Projection).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<Guid, RequirementOpportunityInfo>> GetManyAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0) return new Dictionary<Guid, RequirementOpportunityInfo>();
        var wanted = ids.Distinct().Take(MaxIds).ToList();
        var rows = await (await access.VisibleOpportunitiesAsync(userId, cancellationToken).ConfigureAwait(false))
            .Where(o => wanted.Contains(o.Id)).Select(Projection).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Id);
    }
}
