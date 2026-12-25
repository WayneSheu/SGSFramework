using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.Example.Application.Auditing;
using SGS.Modules.Example.Application.Features.Samples.Commands;
using SGS.Modules.Example.Application.Features.Samples.Dtos;
using SGS.Modules.Example.Application.Features.Samples.Queries;
using SGS.Modules.Example.Controllers.Requests;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.Core.Controllers.Base;
using SGSFramework.Core.Paginations;
using System.Net.Mime;

namespace SGS.Modules.Example.Controllers.V1
{
    /// <summary>
    /// API範例 範例 CRUD Controller（請改名並實作實際功能）。
    /// 寫法對齊 ORG 模組：MediatR 指令 / 查詢 + Result 模式 + ApiControllerBase.HandleResult。
    /// 分頁查詢一律使用 [HttpPost("search")] 並以 Request Body 傳遞參數；
    /// 未預期例外交由全域 Exception Handling 中介軟體處理，Controller 不重複 try/catch。
    /// </summary>
    [ApiController]
    [Authorize]
    [ApiVersion("1")]
    [Route("api/v{version:apiVersion}/example/samples")]
    [ControllerTitle("API範例 範例", Icon = "fa-solid fa-puzzle-piece", Order = 1, Description = "模組說明")]
    [RequiresPermission("Example.SAMPLE.READ")]
    [Produces(MediaTypeNames.Application.Json)]
    [Consumes(MediaTypeNames.Application.Json)]
    public sealed class ExampleSampleController(IMediator mediator, ISampleOperationAuditor auditor) : ApiControllerBase
    {
        /// <summary>分頁查詢範例資料</summary>
        [HttpPost("search")]
        [Function("SearchSamples", "查詢範例", Icon = "fa-solid fa-magnifying-glass", Order = 1, Description = "分頁查詢範例資料", IsMenu = true, Path = "/sgs.modules.example/samples")]
        [RequiresPermission("Example.SAMPLE.READ", "查詢範例", ActionCategory.Basic)]
        [EndpointSummary("分頁查詢範例")]
        [ProducesResponseType(typeof(PagedResult<SampleDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> Search([FromBody] SampleSearchRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var result = await mediator.Send(new SearchSamplesQuery(request), cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }

        /// <summary>依識別碼取得單筆範例</summary>
        [HttpGet("{id:int}")]
        [Function("GetSample", "範例明細", Icon = "fa-solid fa-file-lines", Order = 2, Description = "依識別碼讀取範例明細")]
        [RequiresPermission("Example.SAMPLE.READ", "查詢範例", ActionCategory.Basic)]
        [EndpointSummary("取得單筆範例")]
        [ProducesResponseType(typeof(SampleDto), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Get([FromRoute] int id, CancellationToken cancellationToken)
        {
            var result = await mediator.Send(new GetSampleQuery(id), cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }

        /// <summary>新增範例</summary>
        [HttpPost]
        [Function("CreateSample", "新增範例", Icon = "fa-solid fa-plus", Order = 3, Description = "建立新的範例資料")]
        [RequiresPermission("Example.SAMPLE.CREATE", "新增範例", ActionCategory.Operational)]
        [EndpointSummary("新增範例")]
        [ProducesResponseType(typeof(SampleDto), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Create([FromBody] CreateSampleCommand command, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(command);

            var result = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return HandleResult(result);
            }

            return CreatedAtAction(nameof(Get), new { id = result.Value!.Id, version = "1" }, result.Value);
        }

        /// <summary>更新範例（代碼不可變更）</summary>
        [HttpPut("{id:int}")]
        [Function("UpdateSample", "更新範例", Icon = "fa-solid fa-pen", Order = 4, Description = "更新範例名稱、說明與啟用狀態")]
        [RequiresPermission("Example.SAMPLE.UPDATE", "更新範例", ActionCategory.Operational)]
        [EndpointSummary("更新範例")]
        [ProducesResponseType(typeof(SampleDto), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Update([FromRoute] int id, [FromBody] UpdateSampleRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            var command = new UpdateSampleCommand
            {
                Id = id,
                Name = request.Name,
                Description = request.Description,
                IsActive = request.IsActive
            };

            var result = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }

        /// <summary>刪除範例（軟刪除）</summary>
        [HttpDelete("{id:int}")]
        [Function("DeleteSample", "刪除範例", Icon = "fa-solid fa-trash", Order = 5, Description = "軟刪除範例資料")]
        [RequiresPermission("Example.SAMPLE.DELETE", "刪除範例", ActionCategory.Critical)]
        [EndpointSummary("刪除範例")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Delete([FromRoute] int id, CancellationToken cancellationToken)
        {
            var result = await mediator.Send(new DeleteSampleCommand(id, CurrentUserId), cancellationToken).ConfigureAwait(false);
            auditor.Record(SampleAuditActions.SampleDelete, result.IsSuccess, id, null, result.IsSuccess ? null : result.Error.Code);
            return result.IsSuccess ? NoContent() : HandleResult(result);
        }

        /// <summary>分頁查詢範例變更歷程（資料日誌：範例本身與其附件的新增 / 修改 / 刪除，含新舊值）</summary>
        [HttpPost("{id:int}/history/search")]
        [Function("SearchSampleHistory", "範例變更歷程", Icon = "fa-solid fa-clock-rotate-left", Order = 6, Description = "檢視範例與其附件的資料異動歷程")]
        [RequiresPermission("Example.SAMPLE.HISTORY", "檢視範例變更歷程", ActionCategory.Operational)]
        [EndpointSummary("分頁查詢範例變更歷程")]
        [ProducesResponseType(typeof(PagedResult<SampleHistoryDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> SearchHistory(
            [FromRoute] int id, [FromBody] SampleHistorySearchRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var result = await mediator.Send(new SearchSampleHistoryQuery(id, request), cancellationToken).ConfigureAwait(false);
            return HandleResult(result);
        }
    }
}
