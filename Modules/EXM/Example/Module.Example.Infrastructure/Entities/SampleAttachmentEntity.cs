using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using SGSFramework.Core.Abstractions.Entities.SoftDelet;
using System.ComponentModel;

namespace SGS.Modules.Example.Infrastructure.Entities
{
    /// <summary>
    /// 範例附件實體：只存「業務關聯與檔案中繼資料快照」，實體檔案交由檔案管理（FMS）加密儲存，以 <see cref="FileId"/> 對應。
    /// 為什麼不把檔案內容放進資料庫：FMS 統一負責格式驗證、AES-GCM 信封加密、存取稽核與保留期清除。
    /// </summary>
    [DisplayName("範例附件")]
    [Comment("範例附件（檔案本體存放於 FMS）")]
    public class SampleAttachmentEntity : IAuditable, ISoftDeletable
    {
        public const int FileNameMaxLength = 255;
        public const int ContentTypeMaxLength = 200;
        public const int Sha256Length = 64;

        [DisplayName("識別碼")]
        [Comment("識別碼")]
        public Guid Id { get; private set; }

        [DisplayName("範例識別碼")]
        [Comment("所屬範例 Id")]
        public int SampleId { get; private set; }

        [DisplayName("FMS 檔案識別碼")]
        [Comment("檔案管理（FMS）回傳的檔案 Id")]
        public Guid FileId { get; private set; }

        [DisplayName("原始檔名")]
        [Comment("使用者上傳時的原始檔名")]
        public string OriginalFileName { get; private set; } = string.Empty;

        [DisplayName("內容類型")]
        [Comment("MIME 類型")]
        public string ContentType { get; private set; } = string.Empty;

        [DisplayName("檔案大小")]
        [Comment("檔案大小（位元組）")]
        public long FileSize { get; private set; }

        [DisplayName("SHA-256")]
        [Comment("原始內容 SHA-256（十六進位）")]
        public string Sha256 { get; private set; } = string.Empty;

        [DisplayName("建立者")]
        [Comment("建立者")]
        public string CreatedBy { get; set; } = string.Empty;

        [DisplayName("建立時間")]
        [Comment("建立時間 (UTC)")]
        public DateTimeOffset CreatedAtUtc { get; set; }

        [DisplayName("更新者")]
        [Comment("更新者")]
        public string? UpdatedBy { get; set; }

        [DisplayName("更新時間")]
        [Comment("更新時間 (UTC)")]
        public DateTimeOffset? UpdatedAtUtc { get; set; }

        [DisplayName("是否已刪除")]
        [Comment("是否已刪除（軟刪除）")]
        public bool IsDeleted { get; set; }

        [DisplayName("刪除者")]
        [Comment("刪除者")]
        public string? DeletedBy { get; set; }

        [DisplayName("刪除時間")]
        [Comment("刪除時間 (UTC)")]
        public DateTimeOffset? DeletedOnUtc { get; set; }

        // EF Core 使用
        protected SampleAttachmentEntity()
        {
        }

        /// <summary>軟刪除：標記刪除者與時間（時間由呼叫端以 TimeProvider 提供）；重複呼叫不改變首次刪除資訊。</summary>
        public void MarkDeleted(string deletedBy, DateTimeOffset nowUtc)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(deletedBy);
            if (IsDeleted) return;

            IsDeleted = true;
            DeletedBy = deletedBy;
            DeletedOnUtc = nowUtc;
        }

        /// <summary>工廠方法：以 FMS 上傳結果建立附件紀錄。</summary>
        public static SampleAttachmentEntity Create(
            int sampleId, Guid fileId, string originalFileName, string contentType, long fileSize, string sha256)
        {
            if (sampleId <= 0) throw new ArgumentOutOfRangeException(nameof(sampleId));
            if (fileId == Guid.Empty) throw new ArgumentException("檔案識別碼不可為空。", nameof(fileId));
            ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
            ArgumentException.ThrowIfNullOrWhiteSpace(contentType);

            return new SampleAttachmentEntity
            {
                Id = Guid.NewGuid(),
                SampleId = sampleId,
                FileId = fileId,
                OriginalFileName = originalFileName.Trim(),
                ContentType = contentType.Trim(),
                FileSize = fileSize,
                Sha256 = sha256
            };
        }
    }
}
