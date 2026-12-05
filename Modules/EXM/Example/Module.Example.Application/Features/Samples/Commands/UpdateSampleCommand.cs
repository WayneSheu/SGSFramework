using MediatR;
using Microsoft.EntityFrameworkCore;
using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Infrastructure.Dbcontexts;
using SGS.Modules.Example.Infrastructure.Entities;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Results;
using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.Example.Application.Features.Samples.Commands
{
    /// <summary>更新範例指令（代碼建立後不可變更）</summary>
    public sealed record UpdateSampleCommand : IRequest<Result<SampleDto>>
    {
        public int Id { get; init; }

        [Required(ErrorMessage = "名稱為必填項目。")]
        [StringLength(SampleEntity.NameMaxLength, ErrorMessage = "名稱長度不能超過 50 個字元。")]
        public string Name { get; init; } = string.Empty;

        [StringLength(SampleEntity.DescriptionMaxLength, ErrorMessage = "說明長度不能超過 200 個字元。")]
        public string? Description { get; init; }

        public bool IsActive { get; init; } = true;
    }

    /// <summary>更新範例指令處理器</summary>
    public sealed class UpdateSampleCommandHandler(ExampleDbContext db)
        : IRequestHandler<UpdateSampleCommand, Result<SampleDto>>
    {
        public async Task<Result<SampleDto>> Handle(UpdateSampleCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return Error.Validation("Example_SAMPLE_INVALID", "名稱不可為空。");
            }

            // 需追蹤實體以便 SaveChanges 寫入；已軟刪除者被全域過濾排除，視同不存在
            var entity = await db.Samples.FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken).ConfigureAwait(false);
            if (entity is null)
            {
                return Error.NotFound("Example_SAMPLE_NOT_FOUND", $"找不到 ID 為 {request.Id} 的資料。");
            }

            entity.UpdateDetails(request.Name, request.Description, request.IsActive);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return SampleMapper.ToDto(entity);
        }
    }
}
