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
    /// <summary>新增範例指令</summary>
    public sealed record CreateSampleCommand : IRequest<Result<SampleDto>>
    {
        [Required(ErrorMessage = "代碼為必填項目。")]
        [StringLength(SampleEntity.CodeMaxLength, ErrorMessage = "代碼長度不能超過 20 個字元。")]
        public string Code { get; init; } = string.Empty;

        [Required(ErrorMessage = "名稱為必填項目。")]
        [StringLength(SampleEntity.NameMaxLength, ErrorMessage = "名稱長度不能超過 50 個字元。")]
        public string Name { get; init; } = string.Empty;

        [StringLength(SampleEntity.DescriptionMaxLength, ErrorMessage = "說明長度不能超過 200 個字元。")]
        public string? Description { get; init; }
    }

    /// <summary>新增範例指令處理器</summary>
    public sealed class CreateSampleCommandHandler(ExampleDbContext db)
        : IRequestHandler<CreateSampleCommand, Result<SampleDto>>
    {
        public async Task<Result<SampleDto>> Handle(CreateSampleCommand request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            {
                return Error.Validation("Example_SAMPLE_INVALID", "代碼與名稱不可為空。");
            }

            var code = SampleEntity.NormalizeCode(request.Code);

            // 全域查詢過濾已排除軟刪除資料，與唯一索引（僅計未刪除）一致
            if (await db.Samples.AnyAsync(x => x.Code == code, cancellationToken).ConfigureAwait(false))
            {
                return Error.Conflict("Example_SAMPLE_CODE_DUPLICATED", $"代碼 {code} 已存在。");
            }

            var entity = SampleEntity.Create(code, request.Name, request.Description);
            db.Samples.Add(entity);

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // 併發新增同代碼：唯一索引擋下
                return Error.Conflict("Example_SAMPLE_CODE_DUPLICATED", $"代碼 {code} 已存在。");
            }

            return SampleMapper.ToDto(entity);
        }
    }
}
