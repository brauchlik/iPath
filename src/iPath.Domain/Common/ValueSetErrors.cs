namespace iPath.Domain.Common;

public static class ValueSetErrors
{
    public static readonly Error Unknown =
        Error.Validation("ValueSet.Unknown", "valueSet", "This value set is not loaded on the server, or is not of the right kind.");

    public static readonly Error NotFound = Error.NotFound("ValueSet.NotFound", "The value set does not exist.");

    public static readonly Error BadLanguage = Error.Validation("ValueSet.BadLanguage", "lang", "The language must be two lower-case letters.");

    public static readonly Error BadQuery = Error.Validation("ValueSet.BadQuery", "q", "The query, the paging or the list of codes is out of range.");

    public static Result<string?, Error> Parse(string? id)
    {
        var cleaned = id?.Trim();
        return cleaned is null ? Result<string?, Error>.Success(null)
            : cleaned.Length == 0 ? Result<string?, Error>.Success(string.Empty)
            : cleaned.Length <= ValueSetIds.MaxIdLength && cleaned.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
                ? Result<string?, Error>.Success(cleaned)
                : Unknown;
    }
}
