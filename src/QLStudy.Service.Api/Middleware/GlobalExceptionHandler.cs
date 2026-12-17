using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using TLog;

namespace QLStudy.Service.Api.Middleware;

public sealed class GlobalExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        var logWriter = httpContext.RequestServices.GetService<ILogWriter>();
        var errMsg = $"Unhandled exception on {httpContext.Request.Method} {httpContext.Request.Path}";
        logWriter?.Exception(exception, errMsg, nameof(GlobalExceptionHandler));

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        httpContext.Response.ContentType = "application/problem+json";

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "Lỗi hệ thống máy chủ",
            Detail = "Đã xảy ra lỗi không mong muốn trên máy chủ. Vui lòng thử lại sau."
        };
        problem.Extensions["message"] = problem.Detail;

        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
