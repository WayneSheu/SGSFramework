using MediatR;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Paginations;
using SGSFramework.Core.Results;

namespace SGS.Modules.Example.Application.Features.Samples.Queries
{
    /// <summary>分頁查詢範例附件</summary>
    public sealed record SearchSampleAttachmentsQuery(int SampleId, SampleAttachmentSearchRequest Request)
        : IRequest<Result<PagedResult<SampleAttachmentDto>>>;

    public sealed class SearchSampleAttachmentsQueryHandler(ExampleDbContext db)
        : IRequestHandler<SearchSampleAttachmentsQuery, Result<PagedResult<SampleAttachmentDto>>>
    {
        public async Task<Result<PagedResult<SampleAttachmentDto>>> Handle(SearchSampleAttachmentsQuery request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var req = request.Request ?? new SampleAttachmentSearchRequest();

            var sampleExists = await db.Samples.AsNoTracking().AnyAsync(x => x.Id == request.SampleId, cancellationToken).ConfigureAwait(false);
            if (!sampleExists)
            {
                return Error.NotFound("Example_SAMPLE_NOT_FOUND", $"找不到 ID 為 {request.SampleId} 的資料。");
            }

            var pageIndex = Math.Max(1, req.PageIndex);
            var pageSize = Math.Clamp(req.PageSize, 1, 200);

            var query = db.SampleAttachments.AsNoTracking().Where(x => x.SampleId == request.SampleId);

            if (!string.IsNullOrWhiteSpace(req.Keyword))
            {
                var keyword = req.Keyword.Trim();
                query = query.Where(x => x.OriginalFileName.Contains(keyword));
            }

            var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);

            // 次要排序鍵確保分頁結果穩定
            var entities = await query
                .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
                .Skip((pageIndex - 1) * pageSize).Take(pageSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var items = entities.Select(SampleAttachmentMapper.ToDto).ToList();
            return Result.Success(new PagedResult<SampleAttachmentDto>(items, total, pageIndex, pageSize));
        }
    }
}
