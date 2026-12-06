using SGS.Modules.FMS.Infrastructure.Entities;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.FMS.Application.Services;

/// <summary>實體 → 契約 DTO（不含容器、儲存鍵等實體儲存屬性）</summary>
public static class FileMetadataMapping
{
    public static FileMetadataDto ToDto(this FileMetadata e)
    {
        ArgumentNullException.ThrowIfNull(e);

        return new FileMetadataDto(
            e.Id, e.OriginalFileName, e.Extension, e.ContentType, e.FileSize, e.Sha256, e.Category, e.StorageTarget,
            e.ReferenceType, e.ReferenceId, e.ImageWidth, e.ImageHeight, e.IsDeleted, e.DeletedAtUtc, e.CreatedBy, e.CreatedAtUtc,
            IsEncrypted: e.EncryptionVersion is not null,
            Folder: FolderOf(e.StoredKey),
            FolderId: e.FolderId,
            Classification: e.Classification,
            Description: e.Description);
    }

    /// <summary>儲存鍵為「[資料夾/]yyyy/MM/檔名」，去除最後三段即為資料夾</summary>
    public static string? FolderOf(string storedKey)
    {
        var segments = storedKey.Split('/');
        return segments.Length > 3 ? string.Join('/', segments[..^3]) : null;
    }
}
