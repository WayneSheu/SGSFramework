using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.REQ.Application.Contracts;
using SGS.Modules.REQ.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;

namespace SGS.Modules.REQ.Controllers.V1;

/// <summary>需求文件：清單、明細、草稿編輯（六維度、條目、澄清題）與稽核軌跡。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/req/documents")]
[ControllerTitle("需求文件", Icon = "fa-solid fa-diagram-project", Order = 1, Description = "AI 輔助需求分析：六大維度、需求條目與蘇格拉底澄清題")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class DocumentsController(RequirementDocumentService documents) : ReqControllerBase
{
    private const string Read = "REQ.DOC.READ";
    private const string Edit = "REQ.DOC.EDIT";

    /// <summary>查詢需求文件</summary>
    [HttpPost("search")]
    [Function("SearchRequirementDocuments", "需求分析工作台", Icon = "fa-solid fa-diagram-project", Order = 1, Description = "需求文件清單", IsMenu = true, Path = "/sgs.modules.req/documents")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(PagedList<DocumentListDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedList<DocumentListDto>>> Search([FromBody] DocumentSearchRequest? request, CancellationToken ct = default) =>
        Ok(await documents.SearchAsync(await CallerAsync(ct).ConfigureAwait(false), request ?? new DocumentSearchRequest(), ct).ConfigureAwait(false));

    /// <summary>查詢全部需求文件（審查者／PMO；此權限同時讓其他端點可檢視所有人的文件）</summary>
    [HttpPost("all/search")]
    [Function("SearchAllRequirementDocuments", "查詢全部需求文件", Order = 5, Description = "不限建立者查詢需求文件")]
    [RequiresPermission(AdminPermission, "檢視所有需求文件", ActionCategory.Critical)]
    [ProducesResponseType(typeof(PagedList<DocumentListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedList<DocumentListDto>>> SearchAll([FromBody] DocumentSearchRequest? request, CancellationToken ct = default) =>
        Ok(await documents.SearchAsync(new ReqCaller(CurrentUserId, Actor, true, TraceId), request ?? new DocumentSearchRequest(), ct).ConfigureAwait(false));

    /// <summary>六大維度與允許值目錄</summary>
    [HttpGet("dimension-catalog")]
    [Function("GetRequirementDimensionCatalog", "維度目錄", Order = 2, Description = "六大架構維度與允許值")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<DimensionCatalogDto>), StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<DimensionCatalogDto>> Catalog() => Ok(RequirementDocumentService.GetCatalog());

    /// <summary>取得需求文件（含條目、澄清題、防呆結果與送審阻擋原因）</summary>
    [HttpGet("{id:guid}")]
    [Function("GetRequirementDocument", "取得需求文件", Order = 3, Description = "需求文件明細")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentDto>> Get(Guid id, CancellationToken ct = default) =>
        FromResult(await documents.GetAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    /// <summary>稽核軌跡（Append-only）</summary>
    [HttpGet("{id:guid}/audit-histories")]
    [Function("GetRequirementAuditHistories", "需求稽核軌跡", Order = 4, Description = "需求文件的異動與凍結軌跡")]
    [RequiresPermission(Read, "檢視需求文件")]
    [ProducesResponseType(typeof(IReadOnlyList<AuditHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AuditHistoryDto>>> Audit(Guid id, CancellationToken ct = default) =>
        Ok(await documents.GetAuditAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    /// <summary>建立需求文件</summary>
    [HttpPost]
    [Function("CreateRequirementDocument", "建立需求文件", Order = 10, Description = "建立空白需求文件草稿")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DocumentDto>> Create([FromBody] CreateDocumentRequest request, CancellationToken ct = default)
    {
        var result = await documents.CreateAsync(await CallerAsync(ct).ConfigureAwait(false), request, ct).ConfigureAwait(false);
        return result is { IsSuccess: true, Value: { } dto }
            ? CreatedAtAction(nameof(Get), new { id = dto.Id, version = "1" }, dto)
            : ProblemFrom(result.Error ?? ReqError.NotFound());
    }

    /// <summary>儲存草稿（表頭、六維度、摘要）</summary>
    [HttpPut("{id:guid}")]
    [Function("UpdateRequirementDocument", "儲存需求草稿", Order = 11, Description = "儲存表頭、六大維度與摘要")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DocumentDto>> Update(Guid id, [FromBody] UpdateDocumentRequest request, CancellationToken ct = default) =>
        FromResult(await documents.UpdateAsync(await CallerAsync(ct).ConfigureAwait(false), id, request, ct).ConfigureAwait(false));

    /// <summary>作廢草稿</summary>
    [HttpPost("{id:guid}/cancellation")]
    [Function("CancelRequirementDocument", "作廢需求文件", Order = 12, Description = "作廢尚未凍結的需求文件")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> Cancel(Guid id, CancellationToken ct = default) =>
        FromResult(await documents.CancelAsync(await CallerAsync(ct).ConfigureAwait(false), id, ct).ConfigureAwait(false));

    // ------------------------------ 條目 ------------------------------

    /// <summary>新增需求條目</summary>
    [HttpPost("{id:guid}/items")]
    [Function("AddRequirementItem", "新增需求條目", Order = 20, Description = "新增 FR／NFR／範圍外／限制條目")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> AddItem(Guid id, [FromBody] ItemInput input, CancellationToken ct = default) =>
        FromResult(await documents.AddItemAsync(await CallerAsync(ct).ConfigureAwait(false), id, input, ct).ConfigureAwait(false));

    /// <summary>修改需求條目</summary>
    [HttpPut("{id:guid}/items/{itemId:guid}")]
    [Function("UpdateRequirementItem", "修改需求條目", Order = 21, Description = "修改需求條目")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> UpdateItem(Guid id, Guid itemId, [FromBody] ItemInput input, CancellationToken ct = default) =>
        FromResult(await documents.UpdateItemAsync(await CallerAsync(ct).ConfigureAwait(false), id, itemId, input, ct).ConfigureAwait(false));

    /// <summary>刪除需求條目（連同其澄清題）</summary>
    [HttpDelete("{id:guid}/items/{itemId:guid}")]
    [Function("DeleteRequirementItem", "刪除需求條目", Order = 22, Description = "刪除需求條目")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> DeleteItem(Guid id, Guid itemId, CancellationToken ct = default) =>
        FromResult(await documents.DeleteItemAsync(await CallerAsync(ct).ConfigureAwait(false), id, itemId, ct).ConfigureAwait(false));

    // ------------------------------ 澄清題 ------------------------------

    /// <summary>新增蘇格拉底澄清題</summary>
    [HttpPost("{id:guid}/clarifications")]
    [Function("AddRequirementClarification", "新增澄清題", Order = 30, Description = "新增 A／B／C 情境選擇題")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> AddClarification(Guid id, [FromBody] ClarificationInput input, CancellationToken ct = default) =>
        FromResult(await documents.AddClarificationAsync(await CallerAsync(ct).ConfigureAwait(false), id, input, ct).ConfigureAwait(false));

    /// <summary>修改澄清題</summary>
    [HttpPut("{id:guid}/clarifications/{clarificationId:guid}")]
    [Function("UpdateRequirementClarification", "修改澄清題", Order = 31, Description = "修改澄清題內容")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> UpdateClarification(Guid id, Guid clarificationId, [FromBody] ClarificationInput input, CancellationToken ct = default) =>
        FromResult(await documents.UpdateClarificationAsync(await CallerAsync(ct).ConfigureAwait(false), id, clarificationId, input, ct).ConfigureAwait(false));

    /// <summary>回覆澄清題（選方案、客戶回覆或以預設報價假設接受）</summary>
    [HttpPut("{id:guid}/clarifications/{clarificationId:guid}/answer")]
    [Function("AnswerRequirementClarification", "回覆澄清題", Order = 32, Description = "記錄客戶選擇的方案或回覆")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> AnswerClarification(Guid id, Guid clarificationId, [FromBody] AnswerClarificationRequest request, CancellationToken ct = default) =>
        FromResult(await documents.AnswerClarificationAsync(await CallerAsync(ct).ConfigureAwait(false), id, clarificationId, request, ct).ConfigureAwait(false));

    /// <summary>刪除澄清題</summary>
    [HttpDelete("{id:guid}/clarifications/{clarificationId:guid}")]
    [Function("DeleteRequirementClarification", "刪除澄清題", Order = 33, Description = "刪除澄清題")]
    [RequiresPermission(Edit, "編輯需求文件", ActionCategory.Operational)]
    [ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentDto>> DeleteClarification(Guid id, Guid clarificationId, CancellationToken ct = default) =>
        FromResult(await documents.DeleteClarificationAsync(await CallerAsync(ct).ConfigureAwait(false), id, clarificationId, ct).ConfigureAwait(false));
}
