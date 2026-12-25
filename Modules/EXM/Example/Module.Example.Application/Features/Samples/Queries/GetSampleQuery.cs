using MediatR;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.Example.Application.Features.Samples.Queries
{
    /// <summary>依識別碼取得單筆範例</summary>
    public sealed record GetSampleQuery(int Id) : IRequest<Result<SampleDto>>;

    public sealed class GetSampleQueryHandler(ExampleDbContext db)
        : IRequestHandler<GetSampleQuery, Result<SampleDto>>
    {
        public async Task<Result<SampleDto>> Handle(GetSampleQuery request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            var entity = await db.Samples.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken).ConfigureAwait(false);

            if (entity is null)
            {
                return Error.NotFound("Example_SAMPLE_NOT_FOUND", $"找不到 ID 為 {request.Id} 的資料。");
            }

            return SampleMapper.ToDto(entity);
        }
    }
}
