using Microsoft.EntityFrameworkCore;
using SGSFramework.Core.Abstractions.Entities.AuditLogs;
using SGSFramework.Core.Abstractions.Entities.SoftDelet;
using System.ComponentModel;

namespace SGS.Modules.Example.Infrastructure.Entities
{
    /// <summary>
    /// 範例實體（請替換為實際領域實體）。
    /// <list type="bullet">
    /// <item>實作 <see cref="IAuditable"/>：AuditInterceptor 於新增 / 修改時自動填入 CreatedBy / CreatedAtUtc / UpdatedBy / UpdatedAtUtc。</item>
    /// <item>實作 <see cref="ISoftDeletable"/>：BaseDbContext 自動套用「未刪除」全域查詢過濾；
    /// 模組資料庫註冊僅掛載稽核攔截器，刪除時須呼叫 <see cref="MarkDeleted"/> 明確標記，不可依賴 Remove()。</item>
    /// </list>
    /// </summary>
    [DisplayName("範例實體")]
    [Comment("範例實體")]
    public class SampleEntity : IAuditable, ISoftDeletable
    {
        public const int CodeMaxLength = 20;
        public const int NameMaxLength = 50;
        public const int DescriptionMaxLength = 200;

        [DisplayName("識別碼")]
        [Comment("識別碼")]
        public int Id { get; private set; }

        [DisplayName("代碼")]
        [Comment("代碼（唯一，僅計未刪除資料）")]
        public string Code { get; private set; } = string.Empty;

        [DisplayName("名稱")]
        [Comment("名稱")]
        public string Name { get; private set; } = string.Empty;

        [DisplayName("說明")]
        [Comment("說明")]
        public string? Description { get; private set; }

        [DisplayName("是否啟用")]
        [Comment("是否啟用")]
        public bool IsActive { get; private set; } = true;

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
        protected SampleEntity()
        {
        }

        /// <summary>工廠方法：建立範例實體（代碼一律轉為大寫並去除前後空白）。</summary>
        public static SampleEntity Create(string code, string name, string? description)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(code);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            var entity = new SampleEntity { Code = NormalizeCode(code) };
            entity.UpdateDetails(name, description, isActive: true);
            return entity;
        }

        /// <summary>更新名稱、說明與啟用狀態（代碼建立後不可變更）。</summary>
        public void UpdateDetails(string name, string? description, bool isActive)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            EnsureNotDeleted();

            Name = name.Trim();
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            IsActive = isActive;
        }

        /// <summary>軟刪除：標記刪除者與時間（時間由呼叫端以 TimeProvider 提供）。</summary>
        public void MarkDeleted(string deletedBy, DateTimeOffset nowUtc)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(deletedBy);
            if (IsDeleted) return;

            IsDeleted = true;
            DeletedBy = deletedBy;
            DeletedOnUtc = nowUtc;
        }

        public static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();

        private void EnsureNotDeleted()
        {
            if (IsDeleted)
            {
                throw new InvalidOperationException("已刪除的資料不可修改。");
            }
        }
    }
}
