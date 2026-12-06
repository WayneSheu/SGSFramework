using System.Net.Mime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.FMS.Application.Services;
using SGS.Modules.FMS.Infrastructure.Options;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.FileManagement;
using SGSFramework.Core.Paginations;

namespace SGS.Modules.FMS.Controllers.V1;

/// <summary>儲存配置請求</summary>
/// <param name="Settings">要儲存的配置（不含任何機密）</param>
/// <param name="AcknowledgeStorageChange">已確認變更既有檔案所在儲存目標的位置（並已自行搬移實體檔案）</param>
public sealed record FileSettingsSaveRequest(FileSettingsDocument Settings, bool AcknowledgeStorageChange = false);

/// <summary>儲存目標連線測試請求</summary>
public sealed record FileTargetTestRequest([property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<StorageTarget>))] StorageTarget Target, FileSettingsDocument.TargetSettings Settings);

/// <summary>配置異動紀錄查詢請求</summary>
public sealed record FileSettingsHistoryRequest(int PageIndex = 1, int PageSize = 20);

// 檔案管理配置：與檔案功能同屬「檔案管理」群組（partial），權限獨立為 FMS.CONFIG.*
public sealed partial class FilesController
{
    /// <summary>取得檔案管理配置：生效配置、appsettings 預設與各儲存目標機密的設定狀態（機密本身不會回傳）</summary>
    [HttpGet("settings")]
    [Function("GetFileSettings", "檔案管理配置", Icon = "fa-solid fa-sliders", Order = 3, IsMenu = true, Path = "/sgs.modules.fms/settings", Description = "維護檔案分類、儲存目標與上傳 / 清除 / 浮水印等參數，儲存後即時生效")]
    [RequiresPermission("FMS.CONFIG.READ", "檢視檔案管理配置")]
    [ProducesResponseType(typeof(FileSettingsView), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSettings([FromServices] IFileSettingsService settings, CancellationToken cancellationToken = default) =>
        Ok(await settings.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>儲存配置（驗證通過後即時生效；變更已有檔案的儲存位置須明確確認）</summary>
    [HttpPut("settings")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("UpdateFileSettings", "儲存檔案管理配置", Icon = "fa-solid fa-floppy-disk", Order = 12, Description = "儲存檔案管理配置並即時生效")]
    [RequiresPermission("FMS.CONFIG.UPDATE", "維護檔案管理配置", ActionCategory.Critical)]
    [ProducesResponseType(typeof(FileSettingsView), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateSettings([FromBody] FileSettingsSaveRequest request, [FromServices] IFileSettingsService settings, CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await settings.SaveAsync(request.Settings, request.AcknowledgeStorageChange, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(499);
        }
    }

    /// <summary>還原為 appsettings 預設配置</summary>
    [HttpDelete("settings")]
    [Function("ResetFileSettings", "還原檔案管理預設配置", Icon = "fa-solid fa-rotate-left", Order = 13, Description = "刪除自訂配置，回到 appsettings 預設")]
    [RequiresPermission("FMS.CONFIG.UPDATE", "維護檔案管理配置", ActionCategory.Critical)]
    [ProducesResponseType(typeof(FileSettingsView), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResetSettings([FromServices] IFileSettingsService settings, CancellationToken cancellationToken = default) =>
        Ok(await settings.ResetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>測試儲存目標連線：以候選設定實際寫入、讀回並刪除探測物件，不儲存任何設定</summary>
    [HttpPost("settings/test-target")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("TestFileStorageTarget", "測試儲存目標連線", Icon = "fa-solid fa-plug", Order = 14, Description = "以候選設定測試儲存體可寫入、可讀回")]
    [RequiresPermission("FMS.CONFIG.UPDATE", "維護檔案管理配置", ActionCategory.Critical)]
    [ProducesResponseType(typeof(TargetTestResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> TestTarget([FromBody] FileTargetTestRequest request, [FromServices] IFileSettingsService settings, CancellationToken cancellationToken = default) =>
        Ok(await settings.TestTargetAsync(request.Target, request.Settings, cancellationToken).ConfigureAwait(false));

    /// <summary>配置異動紀錄（分頁，新到舊）</summary>
    [HttpPost("settings/history/search")]
    [Consumes(MediaTypeNames.Application.Json)]
    [Function("SearchFileSettingHistory", "檔案管理配置異動紀錄", Icon = "fa-solid fa-clock-rotate-left", Order = 15, Description = "查詢配置的變更歷程")]
    [RequiresPermission("FMS.CONFIG.READ", "檢視檔案管理配置")]
    [ProducesResponseType(typeof(PagedResult<FileSettingChangeLogDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SearchSettingHistory([FromBody] FileSettingsHistoryRequest request, [FromServices] IFileSettingsService settings, CancellationToken cancellationToken = default) =>
        Ok(await settings.SearchChangeLogsAsync(request.PageIndex, request.PageSize, cancellationToken).ConfigureAwait(false));
}
