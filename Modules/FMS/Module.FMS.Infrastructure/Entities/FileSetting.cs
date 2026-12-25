using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SGS.Modules.FMS.Infrastructure.Entities;

/// <summary>
/// 檔案管理配置覆蓋（fms.FileSettings）：管理者於「檔案管理配置」頁維護的設定，以 JSON 存放，
/// 優先於 appsettings（未自訂時回到 appsettings 預設）。僅存非機密欄位；金鑰、連線字串仍只能由環境變數 / claudesettings.json 注入。
/// </summary>
[DisplayName("檔案管理配置")]
[Comment("檔案管理配置覆蓋：JSON 文件（非機密），優先於 appsettings；機密仍走環境變數")]
public class FileSetting
{
    /// <summary>目前僅使用 <see cref="ConfigKey"/> 一筆</summary>
    public const string ConfigKey = "Config";

    [Comment("設定鍵")]
    public string Key { get; set; } = ConfigKey;

    [Comment("設定內容（JSON）")]
    public string Value { get; set; } = "{}";

    [Comment("最後更新時間（UTC）；多節點以此判斷是否需重新載入")]
    public DateTimeOffset UpdatedAtUtc { get; set; }

    [Comment("最後更新者")]
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>配置異動紀錄（fms.FileSettingChangeLogs）：僅新增，記錄誰在何時改了什麼（不含機密）</summary>
[DisplayName("檔案管理配置異動紀錄")]
[Comment("檔案管理配置異動紀錄：每次儲存或還原預設的差異摘要")]
public class FileSettingChangeLog
{
    [Comment("識別主鍵")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Comment("動作：Update / Reset")]
    public string Action { get; set; } = string.Empty;

    [Comment("異動摘要（欄位：舊值 → 新值）")]
    public string Summary { get; set; } = string.Empty;

    [Comment("異動者")]
    public string ChangedBy { get; set; } = string.Empty;

    [Comment("異動時間（UTC）")]
    public DateTimeOffset ChangedAtUtc { get; set; }
}

public sealed class FileSettingConfiguration : IEntityTypeConfiguration<FileSetting>
{
    public void Configure(EntityTypeBuilder<FileSetting> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("FileSettings", "fms");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(64);
        builder.Property(x => x.Value).IsRequired();
        builder.Property(x => x.UpdatedBy).HasMaxLength(256).IsRequired();
    }
}

public sealed class FileSettingChangeLogConfiguration : IEntityTypeConfiguration<FileSettingChangeLog>
{
    public void Configure(EntityTypeBuilder<FileSettingChangeLog> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("FileSettingChangeLogs", "fms");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Summary).HasMaxLength(4000).IsRequired();
        builder.Property(x => x.ChangedBy).HasMaxLength(256).IsRequired();
        builder.HasIndex(x => x.ChangedAtUtc);
    }
}
