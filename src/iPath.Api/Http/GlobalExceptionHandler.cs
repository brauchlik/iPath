using iPath.Api.Observability;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Http;

public sealed class GlobalExceptionHandler(IProblemDetailsService problemDetails, ILogger<GlobalExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // A unique index can still reject a write that passed the handler's own check (two concurrent requests).
        var (status, title, code) =
            DbExceptions.IsUniqueViolation(exception) ? (StatusCodes.Status409Conflict, "Conflict", "Conflict.UniqueViolation")
            : DbExceptions.IsForeignKeyViolation(exception) ? (StatusCodes.Status409Conflict, "Conflict", "Conflict.ReferenceGone")
            // A concurrency token changed between the handler's read and its save (two editors of one case at once).
            : exception is DbUpdateConcurrencyException ? (StatusCodes.Status409Conflict, "Conflict", "Conflict.Concurrency")
            : exception is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge }
                ? (StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "Request.TooLarge")
            : (StatusCodes.Status500InternalServerError, "An unexpected error occurred", (string?)null);

        if (status == StatusCodes.Status500InternalServerError)
        {
            // The route template, not the path: the text reaches the developer's error log, and a raw path can carry a token or an address.
            logger.LogError(exception, "Unhandled exception for {Method} {Route}", httpContext.Request.Method, ErrorLogRequestPath.Of(httpContext));
        }
        else
        {
            logger.LogWarning("{Code} for {Method} {Path}", code, httpContext.Request.Method, httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Extensions = code is null ? new Dictionary<string, object?>() : new Dictionary<string, object?> { ["code"] = code },
            },
        });
    }
}
