using MediatR;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;

namespace SGS.Modules.Example.Application.Features.Samples.Commands
{
    /// <summary>刪除範例指令（軟刪除）</summary>
    /// <param name="Id">識別碼</param>
    /// <param name="DeletedBy">刪除者（由 Controller 以目前使用者帶入）</param>
    public sealed record DeleteSampleCommand(int Id, string DeletedBy) : IRequest<Result<bool>>;

    /// <summary>刪除範例指令處理器</summary>
    /// <remarks>
    /// 模組資料庫僅掛載稽核攔截器，不會自動把 Remove() 轉為軟刪除，
    /// 因此必須呼叫 <c>MarkDeleted</c>，絕對不要 Remove() 導致實體資料被硬刪除。
    /// </remarks>
    public sealed class DeleteSampleCommandHandler(ExampleDbContext db, TimeProvider? timeProvider = null)
        : IRequestHandler<DeleteSampleCommand, Result<bool>>
    {
        private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

        public async Task<Result<bool>> Handle(DeleteSampleCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            var entity = await db.Samples.FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken).ConfigureAwait(false);
            if (entity is null)
            {
                return Error.NotFound("Example_SAMPLE_NOT_FOUND", $"找不到 ID 為 {request.Id} 的資料。");
            }

            entity.MarkDeleted(string.IsNullOrWhiteSpace(request.DeletedBy) ? "System" : request.DeletedBy, _timeProvider.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return true;
        }
    }
}
