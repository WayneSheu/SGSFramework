using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SGSFramework.Core.Configurations.Management;
using System;
using System.ComponentModel;

namespace SGSFramework.Core.Abstractions.Entities.SystemConfigurations
{
    /// <summary>
    /// 配置管理參數（主系統與外掛模組的集中參數表）。
    /// 唯一鍵為 (ScopeType, ModuleCode, ParamName)；System 範圍的 ModuleCode 固定為空字串。
    /// </summary>
    [DisplayName("配置管理參數")]
    [Comment("配置管理參數：集中管理主系統與外掛模組參數，支援執行期讀取與前端動態渲染。")]
    public class SystemConfiguration
    {
        [DisplayName("識別主鍵")]
        [Comment("識別主鍵")]
        public Guid Id { get; set; } = Guid.NewGuid();

        [DisplayName("範圍類型")]
        [Comment("範圍類型：System（主系統）/ Plugin（外掛模組）")]
        public ConfigScopeType ScopeType { get; set; }

        [DisplayName("模組代碼")]
        [Comment("所屬模組代碼；System 範圍固定為空字串")]
        public string ModuleCode { get; set; } = string.Empty;

        [DisplayName("分類")]
        [Comment("參數分類（前端分組顯示）")]
        public string Category { get; set; } = string.Empty;

        [DisplayName("設定指引")]
        [Comment("設定指引（說明如何取得或設定此參數）")]
        public string? SetupGuide { get; set; }

        [DisplayName("生效階段")]
        [Comment("生效階段：Deploy（部署寫入、唯讀）/ Startup（重啟或重載後生效）/ Runtime（儲存後立即生效）")]
        public ConfigEffectiveStage EffectiveStage { get; set; } = ConfigEffectiveStage.Runtime;

        [DisplayName("參數名稱")]
        [Comment("參數名稱")]
        public string ParamName { get; set; } = string.Empty;

        [DisplayName("說明")]
        [Comment("參數說明")]
        public string Description { get; set; } = string.Empty;

        [DisplayName("預設值")]
        [Comment("預設值（IsMasked 為 true 時，此欄不得存放機密）")]
        public string? DefaultValue { get; set; }

        [DisplayName("參數值")]
        [Comment("參數值；IsMasked 為 true 時儲存密文（enc:v1: 前綴）")]
        public string? ParamValue { get; set; }

        [DisplayName("是否遮蔽")]
        [Comment("是否遮蔽：true 時前端僅顯示遮罩，且參數值以密文儲存")]
        public bool IsMasked { get; set; }

        [DisplayName("是否必填")]
        [Comment("是否必填：true 時不可儲存為空值")]
        public bool IsRequired { get; set; }

        [DisplayName("是否唯讀")]
        [Comment("是否唯讀：true 時不可由前端修改")]
        public bool IsReadOnly { get; set; }

        [DisplayName("版本")]
        [Comment("版本：樂觀鎖與快取同步戳記，每次更新遞增")]
        public long Version { get; set; } = 1;

        [DisplayName("更新時間")]
        [Comment("更新時間")]
        public DateTimeOffset UpdatedAt { get; set; }

        [DisplayName("更新者")]
        [Comment("更新者名稱")]
        public string? UpdatedBy { get; set; }
    }

    public class SystemConfigurationEntityConfiguration : IEntityTypeConfiguration<SystemConfiguration>
    {
        public const int MaxValueLength = 4000;

        public void Configure(EntityTypeBuilder<SystemConfiguration> builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ToTable("SystemConfigurations", "core", t =>
            {
                t.HasCheckConstraint("CK_SystemConfigurations_ScopeType", "[ScopeType] IN ('System','Plugin')");
                t.HasCheckConstraint("CK_SystemConfigurations_EffectiveStage", "[EffectiveStage] IN ('Deploy','Startup','Runtime')");
                t.HasCheckConstraint("CK_SystemConfigurations_ModuleCode",
                    "([ScopeType] = 'System' AND [ModuleCode] = '') OR ([ScopeType] = 'Plugin' AND [ModuleCode] <> '')");
            });

            builder.HasKey(x => x.Id);
            builder.Property(x => x.ScopeType).HasConversion<string>().HasMaxLength(16).IsRequired();
            builder.Property(x => x.EffectiveStage).HasConversion<string>().HasMaxLength(16).IsRequired();
            builder.Property(x => x.ModuleCode).HasMaxLength(100).IsRequired();
            builder.Property(x => x.Category).HasMaxLength(100).IsRequired();
            builder.Property(x => x.ParamName).HasMaxLength(200).IsRequired();
            builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
            builder.Property(x => x.SetupGuide).HasMaxLength(1000);
            builder.Property(x => x.DefaultValue).HasMaxLength(MaxValueLength);
            // 密文長度大於明文，保留較大空間
            builder.Property(x => x.ParamValue).HasMaxLength(MaxValueLength * 2);
            builder.Property(x => x.UpdatedBy).HasMaxLength(256);
            builder.Property(x => x.Version).IsConcurrencyToken();

            builder.HasIndex(x => new { x.ScopeType, x.ModuleCode, x.ParamName }).IsUnique();
            builder.HasIndex(x => new { x.ScopeType, x.ModuleCode, x.Category });
        }
    }
}
