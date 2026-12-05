using SGS.Modules.PUR.Application.Features.Samples.Dtos;
using SGS.Modules.PUR.Infrastructure.Entities;

namespace SGS.Modules.PUR.Application.Features.Samples
{
    /// <summary>實體與 DTO 轉換（Controller 不直接回傳實體）</summary>
    public static class SampleMapper
    {
        public static SampleDto ToDto(SampleEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);

            return new SampleDto
            {
                Id = entity.Id,
                Code = entity.Code,
                Name = entity.Name,
                Description = entity.Description,
                IsActive = entity.IsActive,
                CreatedBy = entity.CreatedBy,
                CreatedAtUtc = entity.CreatedAtUtc,
                UpdatedBy = entity.UpdatedBy,
                UpdatedAtUtc = entity.UpdatedAtUtc
            };
        }
    }
}
