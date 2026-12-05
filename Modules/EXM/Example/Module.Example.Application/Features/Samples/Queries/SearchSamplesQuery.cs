using MediatR;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGSFramework.Core.Paginations;
using SGSFramework.Core.Results;

namespace SGS.Modules.Example.Application.Features.Samples.Queries
{
    /// <summary>分頁查詢範例</summary>
    public sealed record SearchSamplesQuery(SampleSearchRequest Request) : IRequest<Result<PagedResult<SampleDto>>>;

    public sealed class SearchSamplesQueryHandler(ExampleDbContext db)
        : IRequestHandler<SearchSamplesQuery, Result<PagedResult<SampleDto>>>
    {
        public async Task<Result<PagedResult<SampleDto>>> Handle(SearchSamplesQuery request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var req = request.Request ?? new SampleSearchRequest();

            var pageIndex = Math.Max(1, req.PageIndex);
            var pageSize = Math.Clamp(req.PageSize, 1, 200);

            var query = db.Samples.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(req.Keyword))
            {
                var keyword = req.Keyword.Trim();
                query = query.Where(x => x.Code.Contains(keyword)
                                      || x.Name.Contains(keyword)
                                      || (x.Description != null && x.Description.Contains(keyword)));
            }

            if (req.IsActive.HasValue)
            {
                query = query.Where(x => x.IsActive == req.IsActive.Value);
            }

            var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);

            // 排序加上 Id 作為次要鍵，確保分頁結果穩定
            var entities = await query
                .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
                .Skip((pageIndex - 1) * pageSize).Take(pageSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var items = entities.Select(SampleMapper.ToDto).ToList();
            return Result.Success(new PagedResult<SampleDto>(items, total, pageIndex, pageSize));
        }
    }
}
