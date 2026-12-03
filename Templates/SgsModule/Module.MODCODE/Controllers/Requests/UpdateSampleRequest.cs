using System.ComponentModel.DataAnnotations;
using SGS.Modules.MODCODE.Infrastructure.Entities;

namespace SGS.Modules.MODCODE.Controllers.Requests;

/// <summary>更新範例 Request Body（識別碼取自路由，避免路由與 Body 不一致）</summary>
public sealed record UpdateSampleRequest
{
    [Required(ErrorMessage = "名稱為必填項目。")]
    [StringLength(SampleEntity.NameMaxLength, ErrorMessage = "名稱長度不能超過 50 個字元。")]
    public string Name { get; init; } = string.Empty;

    [StringLength(SampleEntity.DescriptionMaxLength, ErrorMessage = "說明長度不能超過 200 個字元。")]
    public string? Description { get; init; }

    public bool IsActive { get; init; } = true;
}
