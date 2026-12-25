using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SGS.Modules.FMS.Infrastructure.Entities;

/// <summary>
/// 虛擬檔案目錄（fms.FileFolders）：只存在於資料庫，用來整理「開放通用端點」分類的檔案；
/// 不影響實體儲存位置（儲存鍵不變），因此建立、改名、搬移檔案都不需要搬動實體檔案。
/// </summary>
[DisplayName("檔案目錄")]
[Comment("虛擬檔案目錄：資料庫中的樹狀整理結構，不影響實體儲存位置")]
public class FileFolder
{
    [Comment("識別主鍵")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Comment("上層目錄；根目錄為 null")]
    public Guid? ParentId { get; set; }

    [Comment("目錄名稱（不含路徑分隔字元）")]
    public string Name { get; set; } = string.Empty;

    [Comment("完整路徑（以 / 串接各層名稱），用於子樹查詢與唯一性；改名時連同子孫一併更新")]
    public string Path { get; set; } = string.Empty;

    [Comment("建立人員")]
    public string CreatedBy { get; set; } = string.Empty;

    [Comment("建立時間")]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [Comment("最後異動人員")]
    public string? UpdatedBy { get; set; }

    [Comment("最後異動時間")]
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

public sealed class FileFolderConfiguration : IEntityTypeConfiguration<FileFolder>
{
    public void Configure(EntityTypeBuilder<FileFolder> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("FileFolders", "fms");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Path).HasMaxLength(500).IsRequired();
        builder.Property(x => x.CreatedBy).HasMaxLength(256).IsRequired();
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);

        builder.HasIndex(x => x.Path).IsUnique();
        builder.HasIndex(x => x.ParentId);
    }
}
