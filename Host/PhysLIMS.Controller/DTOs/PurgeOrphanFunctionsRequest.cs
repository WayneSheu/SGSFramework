using System.ComponentModel.DataAnnotations;

namespace SGSFramework.ApiInfrastructure.DTOs;

/// <summary>
/// 清除孤兒功能請求
/// </summary>
public sealed class PurgeOrphanFunctionsRequest
{
    /// <summary>要清除的功能識別碼 (須來自孤兒功能預覽；伺服器端會重新驗證)，單次上限 500 筆</summary>
    [Required]
    [MinLength(1)]
    [MaxLength(500)]
    public IReadOnlyList<Guid> Ids { get; init; } = [];
}
