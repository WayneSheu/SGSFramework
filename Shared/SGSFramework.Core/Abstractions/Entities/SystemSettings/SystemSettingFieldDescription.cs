using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System;
using System.ComponentModel;

namespace SGSFramework.Core.Abstractions.Entities.SystemSettings
{
    /// <summary>
    /// 系統配置「唯讀系統參數」的欄位說明。由程式內建預設值於啟動時寫入（種子），
    /// 不在畫面上編輯；<see cref="IsCustomized"/> 為 true 的列（如由 DBA 直接調整者）不會被種子覆蓋。
    /// </summary>
    [DisplayName("系統配置欄位說明")]
    [Comment("系統配置唯讀系統參數的欄位說明；由程式內建預設值於啟動時寫入，IsCustomized 為 true 的列不被覆蓋。")]
    public class SystemSettingFieldDescription
    {
        [DisplayName("類別代碼")]
        [Comment("類別代碼（例如 cors、database-settings）")]
        public string CategoryCode { get; set; } = string.Empty;

        [DisplayName("欄位路徑")]
        [Comment("欄位路徑（camelCase，巢狀以 . 分隔；動態名稱以 * 表示，例如 strategies.*.keyAlias）")]
        public string FieldPath { get; set; } = string.Empty;

        [DisplayName("說明")]
        [Comment("欄位說明文字")]
        public string Description { get; set; } = string.Empty;

        [DisplayName("是否已自訂")]
        [Comment("是否已被人工自訂；true 時啟動種子不覆蓋")]
        public bool IsCustomized { get; set; }

        [DisplayName("更新時間")]
        [Comment("更新時間")]
        public DateTimeOffset UpdatedAt { get; set; }
    }

    public class SystemSettingFieldDescriptionConfiguration : IEntityTypeConfiguration<SystemSettingFieldDescription>
    {
        public const int MaxDescriptionLength = 500;

        public void Configure(EntityTypeBuilder<SystemSettingFieldDescription> builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ToTable("SystemSettingFieldDescriptions", "core");
            builder.HasKey(x => new { x.CategoryCode, x.FieldPath });
            builder.Property(x => x.CategoryCode).HasMaxLength(100);
            builder.Property(x => x.FieldPath).HasMaxLength(200);
            builder.Property(x => x.Description).HasMaxLength(MaxDescriptionLength).IsRequired();
        }
    }
}
