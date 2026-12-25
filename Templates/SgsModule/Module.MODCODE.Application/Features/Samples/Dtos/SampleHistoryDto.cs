using System.ComponentModel.DataAnnotations;

namespace SGS.Modules.MODCODE.Application.Features.Samples.Dtos
{
    /// <summary>範例變更歷程項目（來自資料日誌，涵蓋範例本身與其附件）</summary>
    public sealed record SampleHistoryDto
    {
        public long Id { get; init; }
        public DateTimeOffset Timestamp { get; init; }

        /// <summary>異動對象：Sample（範例）/ Attachment（附件）</summary>
        public string Target { get; init; } = string.Empty;

        /// <summary>操作類型：Added / Modified / Deleted / SoftDeleted / Restored</summary>
        public string Action { get; init; } = string.Empty;

        /// <summary>變更欄位（JSON 陣列字串；新增時可能為空）</summary>
        public string? ChangedColumns { get; init; }

        /// <summary>舊值（JSON 物件字串；敏感欄位已由稽核機制遮罩）</summary>
        public string? OldValues { get; init; }

        /// <summary>新值（JSON 物件字串）</summary>
        public string? NewValues { get; init; }

        public string? UserId { get; init; }
        public string? UserName { get; init; }
        public string? RemoteIp { get; init; }
        public string TraceId { get; init; } = string.Empty;
    }

    /// <summary>範例變更歷程分頁查詢條件（POST search；範例識別碼取自路由）</summary>
    public sealed record SampleHistorySearchRequest
    {
        [Range(1, int.MaxValue, ErrorMessage = "頁碼必須大於等於 1。")]
        public int PageIndex { get; init; } = 1;

        [Range(1, 200, ErrorMessage = "每頁筆數必須介於 1 到 200。")]
        public int PageSize { get; init; } = 20;
    }
}
