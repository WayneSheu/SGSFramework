using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SGS.Modules.ORG.Application.Features.Laboratories.Command;
using SGS.Modules.ORG.Application.Features.Laboratories.Queries;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Errors;
using SGSFramework.Core.Paginations;
using SGSFramework.Core.Results;
using System.Security.Claims;

namespace SGS.Modules.ORG.Controllers.V1;

/// <summary>
/// 實驗室支援（使用者於期間內支援其他實驗室，歸屬類別 = Support）
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/org/lab-supports")]
[ControllerTitle("實驗室支援", Icon = "fa-solid fa-handshake-angle", Order = 12, Description = "管理使用者於指定期間內支援其他實驗室")]
[RequiresPermission("ORG.LABSUPPORT.READ")]
public class LabSupportController : ApiControllerBase
{
    private readonly ILogger<LabSupportController> _logger;
    private readonly IMediator _mediator;

    public LabSupportController(ILogger<LabSupportController> logger, IMediator mediator)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
    }

    /// <summary>分頁查詢實驗室支援</summary>
    [HttpPost("search")]
    [Function("SearchLabSupports", "實驗室支援", Icon = "fa-solid fa-handshake-angle", Order = 1, IsMenu = true, Path = "/sgsframework.org/labsupport", Description = "查詢使用者支援其他實驗室之清單")]
    [RequiresPermission("ORG.LABSUPPORT.READ", "查詢實驗室支援")]
    [EndpointSummary("分頁查詢實驗室支援")]
    [ProducesResponseType(typeof(Result<PagedResult<LabSupportDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Search([FromBody] LabSupportSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await _mediator.Send(new SearchLabSupportsQuery(request), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// 狀態統計：以與「分頁查詢」相同的條件，回傳各狀態筆數（支援中、即將到期、尚未開始、已到期、已撤銷）。
    /// 忽略 Status / ExpiringSoon 與分頁，供統計晶片顯示條件下的分布。
    /// </summary>
    [HttpPost("summary")]
    [Function("GetLabSupportSummary", "實驗室支援狀態統計", Icon = "fa-solid fa-chart-simple", Order = 10, Description = "依查詢條件統計各支援狀態的筆數")]
    [RequiresPermission("ORG.LABSUPPORT.READ", "查詢實驗室支援")]
    [EndpointSummary("實驗室支援狀態統計")]
    [ProducesResponseType(typeof(Result<LabSupportSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Summary([FromBody] LabSupportSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await _mediator.Send(new GetLabSupportSummaryQuery(request), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>取得實驗室支援狀態清單（代碼、顯示名稱、說明）</summary>
    [HttpGet("statuses")]
    [Function("GetLabSupportStatuses", "查詢實驗室支援狀態", Icon = "fa-solid fa-list-check", Order = 6, Description = "取得實驗室支援狀態清單（支援中、尚未開始、已到期、已撤銷），供篩選下拉與標籤顯示")]
    [RequiresPermission("ORG.LABSUPPORT.READ", "查詢實驗室支援")]
    [EndpointSummary("查詢實驗室支援狀態")]
    [EndpointDescription("回傳狀態代碼（Active / Upcoming / Expired / Revoked）、顯示名稱與說明。代碼即「分頁查詢實驗室支援」搜尋條件 Status 的值；狀態由後端依現在時間與有效期間計算。")]
    [ProducesResponseType(typeof(Result<IReadOnlyList<LabSupportStatusOption>>), StatusCodes.Status200OK)]
    public IActionResult Statuses() => HandleResult(Result.Success(LabSupportStatuses.All));

    /// <summary>搜尋可指派支援的人員（姓名或員工編號關鍵字）</summary>
    [HttpGet("candidates")]
    [Function("SearchLabSupportCandidates", "查詢可支援人員", Icon = "fa-solid fa-user-magnifying-glass", Order = 4, Description = "以姓名或員工編號搜尋可指派支援的人員")]
    [RequiresPermission("ORG.LABSUPPORT.READ", "查詢實驗室支援")]
    [EndpointSummary("查詢可支援人員")]
    [EndpointDescription("labCategoryId：限定人員主要實驗室所屬的實驗室別（支援實驗室所屬的實驗室別），儲存時後端亦檢核同一規則。")]
    [ProducesResponseType(typeof(Result<List<LabSupportCandidateDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Candidates([FromQuery] string? keyword, [FromQuery] int? labCategoryId, [FromQuery] int take = 50, [FromQuery] string? employeeNo = null, [FromQuery] string? userName = null, CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(new SearchLabSupportCandidatesQuery(keyword, labCategoryId, take, employeeNo, userName), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>新增或更新使用者支援實驗室</summary>
    [HttpPost]
    [Function("SaveLabSupport", "維護實驗室支援", Icon = "fa-solid fa-user-plus", Order = 2, Description = "新增或更新使用者支援實驗室（須設定支援期間）")]
    [RequiresPermission("ORG.LABSUPPORT.MANAGE", "維護實驗室支援")]
    [EndpointSummary("新增或更新實驗室支援")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Save([FromBody] SaveLabSupportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.UserId == Guid.Empty || request.LabId <= 0 || request.TenantLabId == Guid.Empty)
        {
            return BadRequest(Result.Failure<bool>(
                Error.Validation("LABSUPPORT_INVALID_PARAMS", "使用者與支援實驗室為必填。")));
        }

        var operatorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var command = new AssignUserLabCommand(
            request.UserId, request.LabId, request.TenantLabId, LabAssignmentType.Support,
            request.JobTitle, request.EffectiveDate, request.ExpiryDate, operatorId);
        var result = await _mediator.Send(command, cancellationToken);
        if (!result.IsSuccess) _logger.LogWarning("儲存實驗室支援失敗: {Error}", result.Error);
        return HandleResult(result);
    }

    /// <summary>
    /// 批次新增 / 更新實驗室支援：一次指派多位人員，逐筆檢查（主要實驗室、同實驗室別、既有歸屬衝突）。
    /// dryRun=true 只檢查不寫入；否則全有全無（任一筆不合格即整批不建立，回傳 400 與逐筆結果）。
    /// </summary>
    [HttpPost("batch")]
    [Function("BatchSaveLabSupport", "批次新增實驗室支援", Icon = "fa-solid fa-layer-group", Order = 5, Description = "一次指派多位人員支援同一間實驗室，各自檢核後全有全無建立")]
    [RequiresPermission("ORG.LABSUPPORT.MANAGE", "維護實驗室支援")]
    [EndpointSummary("批次新增實驗室支援")]
    [ProducesResponseType(typeof(LabSupportBatchResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(LabSupportBatchResult), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Batch([FromBody] BatchSaveLabSupportRequest request, [FromQuery] bool dryRun = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operatorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var items = (request.Items ?? [])
            .Select(i => new BatchLabSupportItem(i.UserId, i.LabId, i.TenantLabId, i.JobTitle, i.EffectiveDate, i.ExpiryDate))
            .ToList();

        var result = await _mediator.Send(new BatchAssignLabSupportCommand(items, dryRun, operatorId), cancellationToken);
        if (!result.Succeeded && !dryRun) _logger.LogWarning("批次新增實驗室支援未建立：{Message}", result.Message);
        return result.Succeeded ? Ok(result) : BadRequest(result);
    }

    /// <summary>恢復（重新啟用）已撤銷的實驗室支援，沿用原支援期間；期間已結束者須先編輯重設期間</summary>
    [HttpPost("users/{userId:guid}/labs/{labId:int}/restore")]
    [Function("RestoreLabSupport", "恢復實驗室支援", Icon = "fa-solid fa-rotate-left", Order = 8, Description = "恢復已撤銷的實驗室支援（沿用原支援期間）")]
    [RequiresPermission("ORG.LABSUPPORT.MANAGE", "維護實驗室支援")]
    [EndpointSummary("恢復實驗室支援")]
    [EndpointDescription("僅限支援類別且已撤銷者。支援期間已結束時回 400，須先以編輯重新設定期間；恢復時會重新檢核人員主要實驗室與同實驗室別規則。")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Restore([FromRoute] Guid userId, [FromRoute] int labId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || labId <= 0)
        {
            return BadRequest(Result.Failure<bool>(
                Error.Validation("LABSUPPORT_INVALID_PARAMS", "參數無效：UserId 與 LabId 必須為合法數值。")));
        }

        var operatorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = await _mediator.Send(new RestoreLabSupportCommand(userId, labId, operatorId), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// 批次永久刪除「已撤銷」的實驗室支援紀錄（全有全無）；一併刪除各筆的專屬權限。僅限支援類別且已撤銷者，無法復原。
    /// 任一筆不符資格時整批不刪除，回傳 400 與逐筆結果。
    /// </summary>
    [HttpPost("batch-delete")]
    [Function("BatchDeleteRevokedLabSupport", "批次刪除已撤銷實驗室支援", Icon = "fa-solid fa-trash-can-arrow-up", Order = 9, Description = "一次永久刪除多筆已撤銷的實驗室支援紀錄（無法復原）")]
    [RequiresPermission("ORG.LABSUPPORT.MANAGE", "維護實驗室支援")]
    [EndpointSummary("批次刪除已撤銷的實驗室支援")]
    [ProducesResponseType(typeof(LabSupportBatchDeleteResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(LabSupportBatchDeleteResult), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> BatchDeleteRevoked([FromBody] BatchDeleteLabSupportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operatorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var items = (request.Items ?? []).Select(i => new BatchDeleteLabSupportKey(i.UserId, i.LabId)).ToList();
        var result = await _mediator.Send(new BatchDeleteRevokedLabSupportCommand(items, operatorId), cancellationToken);
        return result.Succeeded ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// 永久刪除「已撤銷」的實驗室支援紀錄，並一併刪除該人員在該實驗室的專屬權限。僅限支援類別且已撤銷者，無法復原。
    /// </summary>
    [HttpDelete("users/{userId:guid}/labs/{labId:int}/record")]
    [Function("DeleteRevokedLabSupport", "刪除已撤銷實驗室支援", Icon = "fa-solid fa-trash-can", Order = 7, Description = "永久刪除已撤銷的實驗室支援紀錄（無法復原）")]
    [RequiresPermission("ORG.LABSUPPORT.MANAGE", "維護實驗室支援")]
    [EndpointSummary("刪除已撤銷的實驗室支援")]
    [EndpointDescription("僅限歸屬類別為支援且已撤銷的紀錄；進行中的支援須先撤銷。成功時回傳一併刪除的實驗室專屬權限筆數。")]
    [ProducesResponseType(typeof(Result<int>), StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteRevoked([FromRoute] Guid userId, [FromRoute] int labId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || labId <= 0)
        {
            return BadRequest(Result.Failure<int>(
                Error.Validation("LABSUPPORT_INVALID_PARAMS", "參數無效：UserId 與 LabId 必須為合法數值。")));
        }

        var operatorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = await _mediator.Send(new DeleteRevokedLabSupportCommand(userId, labId, operatorId), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>撤銷（停用）實驗室支援</summary>
    [HttpDelete("users/{userId:guid}/labs/{labId:int}")]
    [Function("RevokeLabSupport", "撤銷實驗室支援", Icon = "fa-solid fa-user-slash", Order = 3, Description = "停用使用者對指定實驗室之支援")]
    [RequiresPermission("ORG.LABSUPPORT.MANAGE", "維護實驗室支援")]
    [EndpointSummary("撤銷實驗室支援")]
    [ProducesResponseType(typeof(Result<bool>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Revoke([FromRoute] Guid userId, [FromRoute] int labId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || labId <= 0)
        {
            return BadRequest(Result.Failure<bool>(
                Error.Validation("LABSUPPORT_INVALID_PARAMS", "參數無效：UserId 與 LabId 必須為合法數值。")));
        }
        var operatorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = await _mediator.Send(new DeactivateUserLabCommand(userId, labId, operatorId), cancellationToken);
        return HandleResult(result);
    }
}

/// <summary>批次刪除已撤銷實驗室支援請求</summary>
public sealed record BatchDeleteLabSupportRequest
{
    public List<BatchDeleteLabSupportItem>? Items { get; init; }
}

/// <summary>批次刪除的單筆（人員 + 支援實驗室）</summary>
public sealed record BatchDeleteLabSupportItem
{
    public Guid UserId { get; init; }
    public int LabId { get; init; }
}

/// <summary>批次新增實驗室支援請求</summary>
public sealed record BatchSaveLabSupportRequest
{
    public List<SaveLabSupportRequest>? Items { get; init; }
}

/// <summary>新增/更新實驗室支援請求</summary>
public sealed record SaveLabSupportRequest
{
    public Guid UserId { get; init; }
    public int LabId { get; init; }
    public Guid TenantLabId { get; init; }
    public string? JobTitle { get; init; }
    public DateTime? EffectiveDate { get; init; }
    public DateTime ExpiryDate { get; init; }
}
