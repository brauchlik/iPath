namespace iPath.Domain.Common;

public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,
    Unauthorized,
    Forbidden,
    TooManyRequests,
    PayloadTooLarge,
    Unavailable,
    Unprocessable,
    RequestTimeout,
}

public sealed record Error(
    ErrorType Type,
    string Code,
    string Description,
    IReadOnlyDictionary<string, string[]>? ValidationErrors = null,
    IReadOnlyDictionary<string, object?>? Data = null)
{
    public static Error Validation(string code, string field, string description) =>
        new(ErrorType.Validation, code, description, new Dictionary<string, string[]> { [field] = [description] });

    public static Error Validation(string code, string field, IReadOnlyList<string> descriptions) =>
        new(ErrorType.Validation, code, string.Join(" ", descriptions), new Dictionary<string, string[]> { [field] = [.. descriptions] });

    public static Error NotFound(string code, string description) => new(ErrorType.NotFound, code, description);

    public static Error Conflict(string code, string description) => new(ErrorType.Conflict, code, description);

    public static Error Unauthorized(string code, string description) => new(ErrorType.Unauthorized, code, description);

    public static Error Forbidden(string code, string description) => new(ErrorType.Forbidden, code, description);

    public static Error TooManyRequests(string code, string description) => new(ErrorType.TooManyRequests, code, description);

    public static Error Unavailable(string code, string description) => new(ErrorType.Unavailable, code, description);

    public static Error Unprocessable(string code, string description) => new(ErrorType.Unprocessable, code, description);

    public static Error RequestTimeout(string code, string description) => new(ErrorType.RequestTimeout, code, description);

    // Data: extra members of the problem answer (which quota).
    public static Error PayloadTooLarge(string code, string description, IReadOnlyDictionary<string, object?>? data = null) =>
        new(ErrorType.PayloadTooLarge, code, description, Data: data);
}
