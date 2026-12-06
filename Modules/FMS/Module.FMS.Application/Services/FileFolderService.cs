using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SGS.Modules.FMS.Application.Auditing;
using SGS.Modules.FMS.Infrastructure.Dbcontexts;
using SGS.Modules.FMS.Infrastructure.Entities;
using SGS.Modules.FMS.Infrastructure.Options;
using SGSFramework.Core.Abstractions.Identities;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.FMS.Application.Services;

/// <param name="FileCount">直接位於此目錄的檔案數（未刪除；不含子目錄）</param>
public sealed record FileFolderDto(Guid Id, Guid? ParentId, string Name, string Path, int FileCount, string CreatedBy, DateTimeOffset CreatedAtUtc);

/// <param name="Moved">實際搬移數</param>
/// <param name="Skipped">略過數（不存在、已刪除，或所屬分類不開放通用端點）</param>
public sealed record MoveFilesResult(int Moved, int Skipped);

/// <summary>
/// 虛擬檔案目錄維護：目錄只存在於資料庫，用來整理開放通用端點的檔案，不改變實體儲存位置；
/// 因此建立、改名、搬移檔案都不需要搬動實體檔案，也不影響加密與存取授權。
/// </summary>
public interface IFileFolderService
{
    Task<IReadOnlyList<FileFolderDto>> ListAsync(CancellationToken cancellationToken = default);

    Task<FileFolderDto> CreateAsync(Guid? parentId, string name, CancellationToken cancellationToken = default);

    /// <summary>改名（子孫目錄路徑一併更新）</summary>
    Task<FileFolderDto> RenameAsync(Guid id, string name, CancellationToken cancellationToken = default);

    /// <summary>搬移目錄到另一個上層目錄（<paramref name="newParentId"/> 為 null 表示移到最上層）；子孫目錄路徑一併更新，檔案歸屬不變</summary>
    Task<FileFolderDto> MoveFolderAsync(Guid id, Guid? newParentId, CancellationToken cancellationToken = default);

    /// <summary>刪除空目錄；仍有子目錄或檔案時拒絕（409），不會連帶刪除檔案</summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>將檔案歸入目錄（<paramref name="folderId"/> 為 null 表示移出目錄）；單次最多 <see cref="MaxMoveBatch"/> 筆</summary>
    Task<MoveFilesResult> MoveFilesAsync(Guid? folderId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken = default);
}

public sealed class FileFolderService(
    FMSDbContext dbContext,
    IOptionsMonitor<FileManagementOptions> options,
    IFileAccessAuditor auditor,
    ICurrentUserService currentUser,
    TimeProvider timeProvider,
    ILogger<FileFolderService> logger) : IFileFolderService
{
    public const int MaxMoveBatch = 500;
    public const int MaxDepth = 8;
    private const int MaxNameLength = 100;
    private const int MaxPathLength = 500;
    private static readonly char[] InvalidNameChars = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    public async Task<IReadOnlyList<FileFolderDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        var folders = await dbContext.FileFolders.AsNoTracking().OrderBy(f => f.Path).ToListAsync(cancellationToken).ConfigureAwait(false);
        var counts = await dbContext.FileMetadatas.AsNoTracking()
            .Where(f => f.FolderId != null && !f.IsDeleted)
            .GroupBy(f => f.FolderId!.Value)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken).ConfigureAwait(false);

        return folders.Select(f => ToDto(f, counts.GetValueOrDefault(f.Id))).ToList();
    }

    public async Task<FileFolderDto> CreateAsync(Guid? parentId, string name, CancellationToken cancellationToken = default)
    {
        name = ValidateName(name);

        string path;
        if (parentId is { } pid)
        {
            var parent = await dbContext.FileFolders.AsNoTracking().FirstOrDefaultAsync(f => f.Id == pid, cancellationToken).ConfigureAwait(false)
                ?? throw new FileRejectedException("上層目錄不存在。", 404);
            path = $"{parent.Path}/{name}";
        }
        else
        {
            path = name;
        }

        EnsurePathValid(path);
        if (await dbContext.FileFolders.AnyAsync(f => f.Path == path, cancellationToken).ConfigureAwait(false))
            throw new FileRejectedException($"目錄「{path}」已存在。", 409);

        var folder = new FileFolder
        {
            ParentId = parentId,
            Name = name,
            Path = path,
            CreatedBy = Actor(),
            CreatedAtUtc = timeProvider.GetUtcNow()
        };
        dbContext.FileFolders.Add(folder);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await AuditAsync($"建立目錄：{path}", cancellationToken).ConfigureAwait(false);
        return ToDto(folder, 0);
    }

    public async Task<FileFolderDto> RenameAsync(Guid id, string name, CancellationToken cancellationToken = default)
    {
        name = ValidateName(name);

        var folder = await dbContext.FileFolders.FirstOrDefaultAsync(f => f.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw new FileRejectedException("目錄不存在。", 404);

        if (string.Equals(folder.Name, name, StringComparison.Ordinal))
            return ToDto(folder, await CountFilesAsync(id, cancellationToken).ConfigureAwait(false));

        var oldPath = folder.Path;
        var parentPath = folder.ParentId is null ? null : oldPath[..oldPath.LastIndexOf('/')];
        var newPath = parentPath is null ? name : $"{parentPath}/{name}";
        EnsurePathValid(newPath);

        if (await dbContext.FileFolders.AnyAsync(f => f.Path == newPath && f.Id != id, cancellationToken).ConfigureAwait(false))
            throw new FileRejectedException($"目錄「{newPath}」已存在。", 409);

        var now = timeProvider.GetUtcNow();
        var actor = Actor();
        var oldPrefix = oldPath + "/";
        var descendants = await dbContext.FileFolders.Where(f => f.Path.StartsWith(oldPrefix)).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var d in descendants)
        {
            var renamed = newPath + "/" + d.Path[oldPrefix.Length..];
            if (renamed.Length > MaxPathLength) throw new FileRejectedException("改名後子目錄路徑超過長度上限。", 400);
            d.Path = renamed;
            d.UpdatedBy = actor;
            d.UpdatedAtUtc = now;
        }

        folder.Name = name;
        folder.Path = newPath;
        folder.UpdatedBy = actor;
        folder.UpdatedAtUtc = now;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await AuditAsync($"目錄改名：{oldPath} → {newPath}（含 {descendants.Count} 個子目錄）", cancellationToken).ConfigureAwait(false);
        return ToDto(folder, await CountFilesAsync(id, cancellationToken).ConfigureAwait(false));
    }

    public async Task<FileFolderDto> MoveFolderAsync(Guid id, Guid? newParentId, CancellationToken cancellationToken = default)
    {
        var folder = await dbContext.FileFolders.FirstOrDefaultAsync(f => f.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw new FileRejectedException("目錄不存在。", 404);

        if (folder.ParentId == newParentId)
            return ToDto(folder, await CountFilesAsync(id, cancellationToken).ConfigureAwait(false));

        var oldPath = folder.Path;
        var oldPrefix = oldPath + "/";
        string newPath;
        if (newParentId is { } pid)
        {
            if (pid == id) throw new FileRejectedException("目錄不可搬到自己底下。", 400);

            var parent = await dbContext.FileFolders.AsNoTracking().FirstOrDefaultAsync(f => f.Id == pid, cancellationToken).ConfigureAwait(false)
                ?? throw new FileRejectedException("目的上層目錄不存在。", 404);
            if (parent.Path.StartsWith(oldPrefix, StringComparison.Ordinal))
                throw new FileRejectedException("目錄不可搬到自己的子目錄底下。", 400);

            newPath = $"{parent.Path}/{folder.Name}";
        }
        else
        {
            newPath = folder.Name;
        }

        var descendants = await dbContext.FileFolders.Where(f => f.Path.StartsWith(oldPrefix)).ToListAsync(cancellationToken).ConfigureAwait(false);

        // 深度：搬移後整棵子樹的最深層不得超過上限；路徑長度同理
        var deepest = descendants.Select(d => newPath + "/" + d.Path[oldPrefix.Length..]).Append(newPath).ToList();
        foreach (var path in deepest) EnsurePathValid(path);

        if (await dbContext.FileFolders.AnyAsync(f => f.Path == newPath && f.Id != id, cancellationToken).ConfigureAwait(false))
            throw new FileRejectedException($"目的位置已有同名目錄「{newPath}」。", 409);

        var now = timeProvider.GetUtcNow();
        var actor = Actor();
        foreach (var d in descendants)
        {
            d.Path = newPath + "/" + d.Path[oldPrefix.Length..];
            d.UpdatedBy = actor;
            d.UpdatedAtUtc = now;
        }

        folder.ParentId = newParentId;
        folder.Path = newPath;
        folder.UpdatedBy = actor;
        folder.UpdatedAtUtc = now;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await AuditAsync($"搬移目錄：{oldPath} → {newPath}（含 {descendants.Count} 個子目錄）", cancellationToken).ConfigureAwait(false);
        return ToDto(folder, await CountFilesAsync(id, cancellationToken).ConfigureAwait(false));
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var folder = await dbContext.FileFolders.FirstOrDefaultAsync(f => f.Id == id, cancellationToken).ConfigureAwait(false)
            ?? throw new FileRejectedException("目錄不存在。", 404);

        if (await dbContext.FileFolders.AnyAsync(f => f.ParentId == id, cancellationToken).ConfigureAwait(false))
            throw new FileRejectedException($"目錄「{folder.Path}」仍有子目錄，請先刪除或搬走子目錄。", 409);

        var fileCount = await CountFilesAsync(id, cancellationToken).ConfigureAwait(false);
        if (fileCount > 0)
            throw new FileRejectedException($"目錄「{folder.Path}」內仍有 {fileCount} 個檔案，請先將檔案移出目錄。", 409);

        // 已虛擬刪除（等待清除）的檔案只是不再歸屬此目錄
        var stale = await dbContext.FileMetadatas.Where(f => f.FolderId == id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var file in stale) file.FolderId = null;

        dbContext.FileFolders.Remove(folder);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await AuditAsync($"刪除目錄：{folder.Path}", cancellationToken).ConfigureAwait(false);
    }

    public async Task<MoveFilesResult> MoveFilesAsync(Guid? folderId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileIds);
        var ids = fileIds.Distinct().ToList();
        if (ids.Count == 0) throw new FileRejectedException("請選擇要搬移的檔案。", 400);
        if (ids.Count > MaxMoveBatch) throw new FileRejectedException($"單次最多搬移 {MaxMoveBatch} 個檔案。", 400);

        string? targetPath = null;
        if (folderId is { } fid)
        {
            targetPath = await dbContext.FileFolders.AsNoTracking().Where(f => f.Id == fid).Select(f => f.Path).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new FileRejectedException("目的目錄不存在。", 404);
        }

        // 不開放通用端點的分類（業務模組檔案）不可整理進目錄，也不會被通用端點看見
        var hidden = options.CurrentValue.Categories.Where(c => !c.Value.AllowGenericApi).Select(c => c.Key).ToList();
        var files = await dbContext.FileMetadatas.Where(f => ids.Contains(f.Id) && !f.IsDeleted && !hidden.Contains(f.Category))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var now = timeProvider.GetUtcNow();
        var actor = Actor();
        foreach (var file in files)
        {
            file.FolderId = folderId;
            file.UpdatedBy = actor;
            file.UpdatedAtUtc = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await AuditAsync($"搬移 {files.Count} 個檔案至 {targetPath ?? "（未歸類）"}", cancellationToken).ConfigureAwait(false);
        return new MoveFilesResult(files.Count, ids.Count - files.Count);
    }

    // ===== 輔助 =====

    private Task<int> CountFilesAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.FileMetadatas.AsNoTracking().CountAsync(f => f.FolderId == id && !f.IsDeleted, cancellationToken);

    private static string ValidateName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) throw new FileRejectedException("目錄名稱不可為空白。", 400);
        if (trimmed.Length > MaxNameLength) throw new FileRejectedException($"目錄名稱最多 {MaxNameLength} 字元。", 400);
        if (trimmed is "." or ".." || trimmed.IndexOfAny(InvalidNameChars) >= 0 || trimmed.Any(char.IsControl))
            throw new FileRejectedException("目錄名稱不可包含 / \\ : * ? \" < > | 與控制字元，也不可為 . 或 ..。", 400);
        return trimmed;
    }

    private static void EnsurePathValid(string path)
    {
        if (path.Length > MaxPathLength) throw new FileRejectedException("目錄路徑超過長度上限。", 400);
        if (path.Count(c => c == '/') + 1 > MaxDepth) throw new FileRejectedException($"目錄最多 {MaxDepth} 層。", 400);
    }

    private static FileFolderDto ToDto(FileFolder f, int fileCount) => new(f.Id, f.ParentId, f.Name, f.Path, fileCount, f.CreatedBy, f.CreatedAtUtc);

    private string Actor() => currentUser.UserName ?? currentUser.UserId ?? "system";

    private async Task AuditAsync(string detail, CancellationToken cancellationToken)
    {
        logger.LogInformation("[FMS] 檔案目錄維護（{Actor}）：{Detail}", Actor(), detail);
        await auditor.RecordAsync(FileAccessActions.Folder, true, null, null, detail, cancellationToken).ConfigureAwait(false);
    }
}
