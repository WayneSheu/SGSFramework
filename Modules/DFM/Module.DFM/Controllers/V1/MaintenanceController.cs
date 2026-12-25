using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>DFM 維運作業（排程以系統帳號呼叫，亦可由具權限者手動執行）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/maintenance")]
[ControllerTitle("表單維運", Icon = "fa-solid fa-broom", Order = 8, Description = "清除未連結的表單上傳等維運作業")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class MaintenanceController(OrphanUploadService orphanUploads) : DfmControllerBase
{
    /// <summary>
    /// 清除未連結上傳：超過 <c>Dfm:OrphanUploadRetentionHours</c> 仍未存入任何填寫紀錄的附件 / 簽名，從檔案管理刪除。
    /// 排程以系統帳號 scope: dfm.upload.purge 每日呼叫，亦可由具權限者手動執行。
    /// </summary>
    [HttpPost("purge-orphan-uploads")]
    [Function("DfmPurgeOrphanUploads", "清除未連結上傳", Order = 1, Description = "刪除超過保留時數仍未連結到填寫紀錄的上傳檔案")]
    [RequiresSystemScope("dfm.upload.purge", Description = "清除未連結的表單上傳檔案", AllowUsers = true)]
    [RequiresPermission(UploadPurge, "清除未連結的表單上傳", ActionCategory.Administrative)]
    [ProducesResponseType(typeof(OrphanUploadPurgeResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<OrphanUploadPurgeResult>> PurgeOrphanUploads(CancellationToken ct = default) =>
        Ok(await orphanUploads.PurgeAsync(ct).ConfigureAwait(false));
}
