using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using System;
using System.Diagnostics;

namespace SGSFramework.Core.Controllers.Filters
{
    /// <summary>
    /// RFC 9457：全域結果篩選器，為所有以 <see cref="ProblemDetails"/> 回應的 MVC 結果（4xx / 5xx）統一附帶 <c>traceId</c>，
    /// 讓維運人員可由回應內容關聯至日誌與分散式追蹤。
    /// 實作 <see cref="IAlwaysRunResultFilter"/>，即使授權、驗證等其他篩選器短路回應也一定會執行；
    /// 已自行設定 <c>traceId</c> 的回應（各模組基底類別既有做法）不會被覆寫。
    /// </summary>
    public sealed class ProblemDetailsTraceIdFilter : IAlwaysRunResultFilter
    {
        /// <summary>
        /// 回應內容中的追蹤識別碼欄位名稱。
        /// </summary>
        public const string TraceIdKey = "traceId";

        /// <inheritdoc />
        public void OnResultExecuting(ResultExecutingContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (context.Result is ObjectResult { Value: ProblemDetails problem })
            {
                ApplyTraceId(problem, context.HttpContext);
            }
        }

        /// <inheritdoc />
        public void OnResultExecuted(ResultExecutedContext context)
        {
            // 回應已寫出，無需處理。
        }

        /// <summary>
        /// 於 <paramref name="problem"/> 補上 <c>traceId</c>，輸出統一為 W3C 追蹤識別碼（32 碼十六進位，對齊 <c>Activity.TraceId</c>），
        /// 無 <see cref="Activity"/> 時退回 <see cref="HttpContext.TraceIdentifier"/>。
        /// 框架預設寫入的 <c>Activity.Id</c>（<c>00-{traceId}-{spanId}-{flags}</c> 格式）會被正規化；
        /// 其他已自行設定的值（各模組基底類別既有做法）則保留原值。
        /// 同時供 <c>ProblemDetailsOptions.CustomizeProblemDetails</c> 使用，確保 MVC 與非 MVC 路徑輸出一致。
        /// </summary>
        public static void ApplyTraceId(ProblemDetails problem, HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(problem);
            ArgumentNullException.ThrowIfNull(httpContext);

            var activity = Activity.Current;
            var traceId = activity is { TraceId: var id } && id != default
                ? id.ToHexString()
                : httpContext.TraceIdentifier;

            if (!problem.Extensions.TryGetValue(TraceIdKey, out var existing) ||
                (activity?.Id is { } frameworkDefault && existing is string text && text == frameworkDefault))
            {
                problem.Extensions[TraceIdKey] = traceId;
            }
        }
    }
}
