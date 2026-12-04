using iPath.Domain.Common;

namespace iPath.Domain.UserFeedback;

public static class FeedbackErrors
{
    public static readonly Error TextRequired = Error.Validation("Feedback.TextRequired", "text", "The feedback needs a text.");

    public static readonly Error TextLength = Error.Validation("Feedback.TextLength", "text", $"The feedback must not be longer than {Feedback.TextMaxLength} characters.");

    public static readonly Error ContextTooLarge = Error.Validation("Feedback.ContextTooLarge", "context", $"The context must not be larger than {Feedback.RawContextMaxLength} characters.");

    public static readonly Error ContextInvalid = Error.Validation("Feedback.ContextInvalid", "context", "The context must be a JSON object.");

    public static readonly Error TooManyIds = Error.Validation("Feedback.TooManyIds", "ids", $"At most {Feedback.MaxIds} feedback at once.");

    public static readonly Error NothingToExport = Error.NotFound("Feedback.NothingToExport", "There is no feedback to export.");
}

// One row per feedback (FB1). Context: the allow-listed JSON the application rebuilt, stored as the string it will be exported as.
public sealed class Feedback : Entity
{
    public const int TextMaxLength = 4000;
    public const int RawContextMaxLength = 16 * 1024;
    public const int ContextMaxLength = 16 * 1024;
    public const int MaxIds = 100;
    public const int MaxExportAll = 500;

    private Feedback(Guid id, Guid userId, string text, string context, DateTimeOffset createdOn) : base(id)
    {
        UserId = userId;
        Text = text;
        Context = context;
        CreatedOn = createdOn;
    }

    public Guid UserId { get; private set; }

    public string Text { get; private set; }

    public string Context { get; private set; }

    public DateTimeOffset CreatedOn { get; private set; }

    public DateTimeOffset? ExportedOn { get; private set; }

    // Plain text: control and format characters out, line breaks kept. A NUL is refused, never repaired.
    public static Result<string, Error> CleanText(string? text)
    {
        var cleaned = DisplayText.CleanLines(text);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return FeedbackErrors.TextRequired;
        }

        return cleaned.Length > TextMaxLength ? FeedbackErrors.TextLength : cleaned;
    }

    public static Feedback Create(Guid id, Guid userId, string cleanedText, string context, DateTimeOffset now) =>
        new(id, userId, cleanedText, context, now);

    // The first export date stays.
    public void MarkExported(DateTimeOffset now) => ExportedOn ??= now;
}
