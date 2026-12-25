using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.Example.Application.Features.Samples.Dtos
{
    /// <summary>範例附件資料傳輸物件（不含 FMS 內部檔案識別碼以外的儲存細節）</summary>
    public sealed record SampleAttachmentDto
    {
        public Guid Id { get; init; }
        public int SampleId { get; init; }
        public string OriginalFileName { get; init; } = string.Empty;
        public string ContentType { get; init; } = string.Empty;
        public long FileSize { get; init; }
        public string Sha256 { get; init; } = string.Empty;
        public string CreatedBy { get; init; } = string.Empty;
        public DateTimeOffset CreatedAtUtc { get; init; }
    }

    /// <summary>範例附件分頁查詢條件（POST search，Request Body 傳遞；範例識別碼取自路由）</summary>
    public sealed record SampleAttachmentSearchRequest
    {
        /// <summary>檔名關鍵字</summary>
        [StringLength(100, ErrorMessage = "關鍵字長度不能超過 100 個字元。")]
        public string? Keyword { get; init; }

        [Range(1, int.MaxValue, ErrorMessage = "頁碼必須大於等於 1。")]
        public int PageIndex { get; init; } = 1;

        [Range(1, 200, ErrorMessage = "每頁筆數必須介於 1 到 200。")]
        public int PageSize { get; init; } = 20;
    }
}
