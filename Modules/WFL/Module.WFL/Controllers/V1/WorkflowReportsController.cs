using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SGS.Modules.WFL.Application.Contracts;
using SGS.Modules.WFL.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;

namespace SGS.Modules.WFL.Controllers.V1;

/// <summary>流程績效報表：處理量、耗時、逾時率、退回率與瓶頸分析（唯讀）。</summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/wf/reports")]
[ControllerTitle("流程分析", Icon = "fa-solid fa-chart-column", Order = 7, Description = "簽核流程績效與瓶頸分析")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class WorkflowReportsController(WorkflowReportService reports) : WflControllerBase
{
    /// <summary>依期間、業務模組與流程定義彙總績效（期間以起單時間計，最長 366 天）</summary>
    [HttpPost("summary")]
    [Function("WflReportSummary", "流程績效報表", Icon = "fa-solid fa-chart-column", Order = 1, Description = "流程處理量、耗時、逾時率、退回率與瓶頸", IsMenu = true, Path = "/sgs.modules.wfl/reports")]
    [RequiresPermission(ReportRead, "檢視流程績效報表")]
    [ProducesResponseType(typeof(WorkflowReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<WorkflowReportDto>> Summary([FromBody] WorkflowReportRequest? request, CancellationToken ct = default) =>
        FromResult(await reports.BuildAsync(request ?? new WorkflowReportRequest(), ct).ConfigureAwait(false));
}
