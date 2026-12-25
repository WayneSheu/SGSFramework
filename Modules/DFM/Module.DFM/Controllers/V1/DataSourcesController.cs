using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGS.Modules.DFM.Application.Contracts;
using SGS.Modules.DFM.Application.Services;
using SGSFramework.Core.Abstractions.Attributes;
using SGSFramework.Core.Abstractions.Permissions.Enums;
using SGSFramework.DynamicForms.Schema;

namespace SGS.Modules.DFM.Controllers.V1;

/// <summary>
/// 已登記的資料來源與非同步函式。前端只能以代碼取用（不接受任意 URL，避免 SSRF）。
/// </summary>
[ApiController]
[Authorize]
[ApiVersion("1")]
[Route("api/v{version:apiVersion}/dfm/datasources")]
[ControllerTitle("表單資料來源", Icon = "fa-solid fa-database", Order = 4, Description = "動態表單下拉選項來源")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class DataSourcesController(DataSourceService dataSources, SubmissionService submissions) : DfmControllerBase
{
    /// <summary>列出已登記的資料來源</summary>
    [HttpGet]
    [Function("DfmListDataSources", "列出資料來源", Order = 1, Description = "設計器可選用的資料來源")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(IReadOnlyList<DataSourceInfoDto>), StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<DataSourceInfoDto>> List() => Ok(dataSources.ListDataSources());

    /// <summary>列出已登記的非同步函式</summary>
    [HttpGet("functions")]
    [Function("DfmListAsyncFunctions", "列出非同步函式", Order = 2, Description = "設計器可選用的非同步驗證函式")]
    [RequiresPermission(FormRead, "檢視動態表單定義")]
    [ProducesResponseType(typeof(IReadOnlyList<AsyncFunctionInfoDto>), StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<AsyncFunctionInfoDto>> Functions() => Ok(dataSources.ListAsyncFunctions());

    /// <summary>取得資料來源選項（級聯時帶父欄位值）</summary>
    [HttpPost("{code}/options")]
    [Function("DfmDataSourceOptions", "取得選項", Order = 3, Description = "依資料來源代碼取得下拉選項")]
    [RequiresPermission(SubmissionFill, "填寫動態表單", ActionCategory.Operational)]
    [ProducesResponseType(typeof(IReadOnlyList<FieldOption>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<FieldOption>>> Options(string code, [FromBody] DataSourceOptionsRequest? request, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct).ConfigureAwait(false);
        request ??= new DataSourceOptionsRequest();

        // 填寫：只回應該表單版本宣告過的資料來源；未帶版本（設計器預覽）須具表單檢視權限
        if (request.FormVersionId is not null)
            return FromResult(await submissions.OptionsForFormAsync(code, request, actor, ct).ConfigureAwait(false));

        var auth = HttpContext.RequestServices.GetRequiredService<IPermissionAuthorizationService>();
        if (!await auth.HasPermissionAsync(User, FormRead, ct).ConfigureAwait(false))
            return ProblemFrom(DfmErrors.Forbidden("需指定表單版本，或具備表單檢視權限（設計預覽）。"));
        return FromResult(await dataSources.GetOptionsAsync(code, request, actor, ct).ConfigureAwait(false));
    }
}
