using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.Example.Application.Features.Samples.Dtos
{
    /// <summary>範例資料傳輸物件</summary>
    public sealed record SampleDto
    {
        public int Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public bool IsActive { get; init; }
        public string CreatedBy { get; init; } = string.Empty;
        public DateTimeOffset CreatedAtUtc { get; init; }
        public string? UpdatedBy { get; init; }
        public DateTimeOffset? UpdatedAtUtc { get; init; }
    }

    /// <summary>範例分頁查詢條件（POST search，Request Body 傳遞）</summary>
    public sealed record SampleSearchRequest
    {
        /// <summary>綜合關鍵字：代碼、名稱、說明</summary>
        [StringLength(100, ErrorMessage = "關鍵字長度不能超過 100 個字元。")]
        public string? Keyword { get; init; }

        /// <summary>啟用狀態；null＝全部</summary>
        public bool? IsActive { get; init; }

        [Range(1, int.MaxValue, ErrorMessage = "頁碼必須大於等於 1。")]
        public int PageIndex { get; init; } = 1;

        [Range(1, 200, ErrorMessage = "每頁筆數必須介於 1 到 200。")]
        public int PageSize { get; init; } = 20;
    }
}
