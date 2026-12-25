using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Infrastructure.Entities;

namespace SGS.Modules.Example.Application.Features.Samples
{
    /// <summary>附件實體 → DTO 對應（刻意不引入 AutoMapper，保持輕量）</summary>
    public static class SampleAttachmentMapper
    {
        public static SampleAttachmentDto ToDto(SampleAttachmentEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);

            return new SampleAttachmentDto
            {
                Id = entity.Id,
                SampleId = entity.SampleId,
                OriginalFileName = entity.OriginalFileName,
                ContentType = entity.ContentType,
                FileSize = entity.FileSize,
                Sha256 = entity.Sha256,
                CreatedBy = entity.CreatedBy,
                CreatedAtUtc = entity.CreatedAtUtc
            };
        }
    }
}
