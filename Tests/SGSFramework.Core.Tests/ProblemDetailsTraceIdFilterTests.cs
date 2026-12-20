using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using SGSFramework.Core.Controllers.Filters;
using Xunit;

namespace SGSFramework.Core.Tests;

public sealed class ProblemDetailsTraceIdFilterTests
{
    private const string TraceId = "0af7651916cd43dd8448eb211c80319c";

    private static ResultExecutingContext CreateContext(IActionResult result)
    {
        var httpContext = new DefaultHttpContext { TraceIdentifier = TraceId };
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new ResultExecutingContext(actionContext, new List<IFilterMetadata>(), result, controller: new object());
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status401Unauthorized)]
    [InlineData(StatusCodes.Status403Forbidden)]
    [InlineData(StatusCodes.Status500InternalServerError)]
    public void 手動建立的ProblemDetails應補上traceId(int statusCode)
    {
        var problem = new ProblemDetails { Status = statusCode, Title = "測試" };
        var context = CreateContext(new ObjectResult(problem) { StatusCode = statusCode });

        new ProblemDetailsTraceIdFilter().OnResultExecuting(context);

        problem.Extensions.Should().ContainKey("traceId");
        problem.Extensions["traceId"].Should().Be(TraceId);
    }

    [Fact]
    public void ValidationProblemDetails同樣應補上traceId()
    {
        var problem = new ValidationProblemDetails { Status = StatusCodes.Status400BadRequest };
        var context = CreateContext(new BadRequestObjectResult(problem));

        new ProblemDetailsTraceIdFilter().OnResultExecuting(context);

        problem.Extensions["traceId"].Should().Be(TraceId);
    }

    [Fact]
    public void 已自行設定traceId者不應被覆寫()
    {
        var problem = new ProblemDetails { Status = StatusCodes.Status500InternalServerError };
        problem.Extensions["traceId"] = "module-own-trace-id";
        var context = CreateContext(new ObjectResult(problem));

        new ProblemDetailsTraceIdFilter().OnResultExecuting(context);

        problem.Extensions["traceId"].Should().Be("module-own-trace-id");
    }

    [Fact]
    public void 非ProblemDetails的結果不應被修改()
    {
        var payload = new { name = "ok" };
        var context = CreateContext(new OkObjectResult(payload));

        var act = () => new ProblemDetailsTraceIdFilter().OnResultExecuting(context);

        act.Should().NotThrow();
        context.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeSameAs(payload);
    }

    [Fact]
    public void 非ObjectResult的結果應直接略過()
    {
        var context = CreateContext(new StatusCodeResult(StatusCodes.Status404NotFound));

        var act = () => new ProblemDetailsTraceIdFilter().OnResultExecuting(context);

        act.Should().NotThrow();
    }

    [Fact]
    public void ApplyTraceId可供非MVC路徑共用()
    {
        var problem = new ProblemDetails { Status = StatusCodes.Status503ServiceUnavailable };
        var httpContext = new DefaultHttpContext { TraceIdentifier = TraceId };

        ProblemDetailsTraceIdFilter.ApplyTraceId(problem, httpContext);

        problem.Extensions["traceId"].Should().Be(TraceId);
    }

    [Fact]
    public void 有Activity時traceId應為32碼W3C追蹤識別碼()
    {
        using var activity = new System.Diagnostics.Activity("test-request");
        activity.SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C);
        activity.Start();
        var problem = new ProblemDetails { Status = StatusCodes.Status401Unauthorized };
        var httpContext = new DefaultHttpContext { TraceIdentifier = TraceId };

        ProblemDetailsTraceIdFilter.ApplyTraceId(problem, httpContext);

        problem.Extensions["traceId"].Should().Be(activity.TraceId.ToHexString());
        ((string)problem.Extensions["traceId"]!).Should().HaveLength(32);
        activity.Stop();
    }

    [Fact]
    public void 框架預設寫入的ActivityId應被正規化為32碼追蹤識別碼()
    {
        using var activity = new System.Diagnostics.Activity("test-request");
        activity.SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C);
        activity.Start();
        var problem = new ProblemDetails { Status = StatusCodes.Status404NotFound };
        problem.Extensions["traceId"] = activity.Id; // 模擬 ProblemDetailsService 預設行為：00-{traceId}-{spanId}-{flags}
        var httpContext = new DefaultHttpContext { TraceIdentifier = TraceId };

        ProblemDetailsTraceIdFilter.ApplyTraceId(problem, httpContext);

        problem.Extensions["traceId"].Should().Be(activity.TraceId.ToHexString());
        activity.Stop();
    }

    [Fact]
    public void 模組自訂的traceId即使在有Activity時也不應被覆寫()
    {
        using var activity = new System.Diagnostics.Activity("test-request");
        activity.SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C);
        activity.Start();
        var problem = new ProblemDetails { Status = StatusCodes.Status400BadRequest };
        problem.Extensions["traceId"] = "module-own-trace-id";

        ProblemDetailsTraceIdFilter.ApplyTraceId(problem, new DefaultHttpContext { TraceIdentifier = TraceId });

        problem.Extensions["traceId"].Should().Be("module-own-trace-id");
        activity.Stop();
    }

    [Fact]
    public void ApplyTraceId傳入null應拋出ArgumentNullException()
    {
        var httpContext = new DefaultHttpContext();

        var actProblem = () => ProblemDetailsTraceIdFilter.ApplyTraceId(null!, httpContext);
        var actContext = () => ProblemDetailsTraceIdFilter.ApplyTraceId(new ProblemDetails(), null!);

        actProblem.Should().Throw<ArgumentNullException>();
        actContext.Should().Throw<ArgumentNullException>();
    }
}
