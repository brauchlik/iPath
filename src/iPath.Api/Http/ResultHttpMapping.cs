using iPath.Domain.Common;

namespace iPath.Api.Http;

// The single mapping from a use case Result to an HTTP response; every failure becomes RFC 9457 ProblemDetails.
public static class ResultHttpMapping
{
    public static IResult ToHttpResult<TValue>(this Result<TValue, Error> result, Func<TValue, IResult> onSuccess) =>
        result.Match(onSuccess, e => ToProblem(e));

    // More: what the client needs to act on this refusal (the legacy password change), next to the code.
    public static IResult ToProblem(Error error, IReadOnlyDictionary<string, object?>? more = null) => error.Type switch
    {
        ErrorType.Validation => TypedResults.ValidationProblem(
            error.ValidationErrors ?? new Dictionary<string, string[]>(),
            detail: error.Description,
            extensions: Extensions(error, more)),
        ErrorType.NotFound => Problem(StatusCodes.Status404NotFound, "Not Found", error, more),
        ErrorType.Conflict => Problem(StatusCodes.Status409Conflict, "Conflict", error, more),
        ErrorType.Unauthorized => Problem(StatusCodes.Status401Unauthorized, "Unauthorized", error, more),
        ErrorType.Forbidden => Problem(StatusCodes.Status403Forbidden, "Forbidden", error, more),
        ErrorType.TooManyRequests => Problem(StatusCodes.Status429TooManyRequests, "Too Many Requests", error, more),
        ErrorType.PayloadTooLarge => Problem(StatusCodes.Status413PayloadTooLarge, "Payload Too Large", error, more),
        ErrorType.Unavailable => Problem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", error, more),
        ErrorType.Unprocessable => Problem(StatusCodes.Status422UnprocessableEntity, "Unprocessable Content", error, more),
        ErrorType.RequestTimeout => Problem(StatusCodes.Status408RequestTimeout, "Request Timeout", error, more),
        _ => throw new ArgumentOutOfRangeException(nameof(error), error.Type, "Unknown error type."),
    };

    private static IResult Problem(int statusCode, string title, Error error, IReadOnlyDictionary<string, object?>? more) =>
        TypedResults.Problem(statusCode: statusCode, title: title, detail: error.Description, extensions: Extensions(error, more));

    private static Dictionary<string, object?> Extensions(Error error, IReadOnlyDictionary<string, object?>? more)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = error.Code };
        foreach (var (key, value) in error.Data ?? new Dictionary<string, object?>())
        {
            extensions[key] = value;
        }

        foreach (var (key, value) in more ?? new Dictionary<string, object?>())
        {
            extensions[key] = value;
        }

        return extensions;
    }
}
