using System.Net.Mime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.FMS.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.FileManagement;

namespace SGS.Modules.FMS.Controllers.V1;

public sealed record FolderCreateRequest(Guid? ParentId, string Name);

public sealed record FolderRenameRequest(string Name);

/// <param name="ParentId">新的上層目錄；null 表示移到最上層</param>
public sealed record FolderMoveRequest(Guid? ParentId);

/// <param name="FolderId">目的目錄；null 表示移出目錄（未歸類）</param>
public sealed record FolderMoveFilesRequest(Guid? FolderId, List<Guid> FileIds);

public sealed record StorageScanRequest([property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<StorageTarget>))] StorageTarget? Target = null, int MaxObjects = StorageConsistencyService.DefaultMaxObjects, int GraceMinutes = 60);

public sealed record StorageCleanOrphansRequest([property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<StorageTarget>))] StorageTarget Target, string Container, int GraceMinutes = 60, int MaxDelete = 1000, bool DryRun = true);

// 檔案目錄維護：虛擬目錄（只整理、不動實體檔案）與儲存體一致性維護（孤兒 / 遺失）
public sealed partial class FilesController
{
    /// <summary>取得虛擬檔案目錄樹（扁平清單，含各目錄直屬檔案數）</summary>
    [HttpGet("folders")]
    [Function("GetFileFolders", "檔案目錄維護", Icon = "fa-solid fa-folder-tree", Order = 4, IsMenu = true, Path = "/sgs.modules.fms/folders", Description = "維護虛擬檔案目錄與儲存體一致性（孤兒 / 遺失檔案）")]
    // 選單節點以權限鍵為 Key：不可與「檔案清單」共用 FMS.FILE.READ，否則選單同步會視為已存在而不建立節點
    [RequiresPermission("FMS.FOLDER.READ", "檢視檔案目錄")]
    [ProducesResponseType(typeof(IReadOnlyList<FileFolderDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFolders([FromServices] IFileFolderService folders, CancellationToken cancellationToken = default) =>
        Ok(await folders.ListAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>建立目錄（ParentId 為 null 時建立於最上層）</summary>
    [HttpPost("folders")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("CreateFileFolder", "建立檔案目錄", Icon = "fa-solid fa-folder-plus", Order = 16, Description = "建立虛擬檔案目錄")]
    [RequiresPermission("FMS.FILE.UPLOAD", "上傳檔案", ActionCategory.Operational)]
    [ProducesResponseType(typeof(FileFolderDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateFolder([FromBody] FolderCreateRequest request, [FromServices] IFileFolderService folders, CancellationToken cancellationToken = default) =>
        Ok(await folders.CreateAsync(request.ParentId, request.Name, cancellationToken).ConfigureAwait(false));

    /// <summary>目錄改名（子目錄路徑一併更新）</summary>
    [HttpPut("folders/{id:guid}")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("RenameFileFolder", "檔案目錄改名", Icon = "fa-solid fa-pen", Order = 17, Description = "修改虛擬檔案目錄名稱")]
    [RequiresPermission("FMS.FILE.UPLOAD", "上傳檔案", ActionCategory.Operational)]
    [ProducesResponseType(typeof(FileFolderDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RenameFolder(Guid id, [FromBody] FolderRenameRequest request, [FromServices] IFileFolderService folders, CancellationToken cancellationToken = default) =>
        Ok(await folders.RenameAsync(id, request.Name, cancellationToken).ConfigureAwait(false));

    /// <summary>搬移目錄到另一個上層目錄（ParentId 為 null 表示移到最上層）；子目錄一併搬移，不影響檔案歸屬</summary>
    [HttpPost("folders/{id:guid}/move")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("MoveFileFolder", "搬移檔案目錄", Icon = "fa-solid fa-folder-tree", Order = 22, Description = "把虛擬檔案目錄搬到另一個上層目錄")]
    [RequiresPermission("FMS.FILE.UPLOAD", "上傳檔案", ActionCategory.Operational)]
    [ProducesResponseType(typeof(FileFolderDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> MoveFolder(Guid id, [FromBody] FolderMoveRequest request, [FromServices] IFileFolderService folders, CancellationToken cancellationToken = default) =>
        Ok(await folders.MoveFolderAsync(id, request.ParentId, cancellationToken).ConfigureAwait(false));

    /// <summary>刪除空目錄（仍有子目錄或檔案時回 409）</summary>
    [HttpDelete("folders/{id:guid}")]
    [Function("DeleteFileFolder", "刪除檔案目錄", Icon = "fa-solid fa-folder-minus", Order = 18, Description = "刪除沒有子目錄與檔案的虛擬目錄")]
    [RequiresPermission("FMS.FILE.DELETE", "刪除檔案", ActionCategory.Critical)]
    public async Task<IActionResult> DeleteFolder(Guid id, [FromServices] IFileFolderService folders, CancellationToken cancellationToken = default)
    {
        await folders.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>將檔案歸入目錄（FolderId 為 null 表示移出目錄）；不影響實體儲存位置</summary>
    [HttpPost("folders/move-files")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("MoveFilesToFolder", "搬移檔案至目錄", Icon = "fa-solid fa-folder-open", Order = 19, Description = "將檔案整理到虛擬目錄")]
    [RequiresPermission("FMS.FILE.UPLOAD", "上傳檔案", ActionCategory.Operational)]
    [ProducesResponseType(typeof(MoveFilesResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> MoveFiles([FromBody] FolderMoveFilesRequest request, [FromServices] IFileFolderService folders, CancellationToken cancellationToken = default) =>
        Ok(await folders.MoveFilesAsync(request.FolderId, request.FileIds ?? [], cancellationToken).ConfigureAwait(false));

    /// <summary>儲存體一致性掃描：找出孤兒物件（儲存體有、資料庫沒有）與遺失檔案（資料庫有、儲存體沒有）；唯讀</summary>
    [HttpPost("maintenance/storage/scan")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("ScanFileStorage", "儲存體一致性掃描", Icon = "fa-solid fa-magnifying-glass-chart", Order = 20, Description = "比對資料庫與儲存體，找出孤兒與遺失檔案（唯讀）")]
    [RequiresSystemScope("files.maintenance", Description = "檔案儲存維護（一致性掃描）", AllowUsers = true)]
    [RequiresPermission("FMS.FILE.PURGE", "清除已刪除檔案", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(StorageScanResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> ScanStorage([FromBody] StorageScanRequest request, [FromServices] IStorageConsistencyService consistency, CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await consistency.ScanAsync(request.Target, request.MaxObjects, request.GraceMinutes, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }
    }

    /// <summary>清除孤兒物件（不可復原）：僅刪除超過寬限時間且逐筆確認資料庫無紀錄者；DryRun = true 時只試算</summary>
    [HttpPost("maintenance/storage/clean-orphans")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("CleanFileStorageOrphans", "清除儲存體孤兒物件", Icon = "fa-solid fa-broom", Order = 21, Description = "刪除儲存體中沒有資料庫紀錄的孤兒物件（不可復原）")]
    [RequiresSystemScope("files.maintenance", Description = "檔案儲存維護（清除孤兒物件）", AllowUsers = true)]
    [RequiresPermission("FMS.FILE.PURGE", "清除已刪除檔案", ActionCategory.Critical)]
    [ProducesResponseType(typeof(OrphanCleanResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> CleanOrphans([FromBody] StorageCleanOrphansRequest request, [FromServices] IStorageConsistencyService consistency, CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await consistency.CleanOrphansAsync(request.Target, request.Container, request.GraceMinutes, request.MaxDelete, request.DryRun, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }
    }
}
