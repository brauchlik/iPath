using iPath.Application.Mail;

namespace iPath.Application.EmailImport;

// The confirmation to the sender of a mail (English, neutral): never the case text. Outcome: Published, Draft or NotImported. Reason: a stable code (what the
// sender can act on: ContentRequired, NotAllowedInGroup, ...). Link: the case, for Published and Draft. Files: the attachments left out, by name, with the code.
public sealed record EmailImportConfirmationMail(
    string UserName,
    string Outcome,
    string? Link,
    string? GroupName,
    string? Reason,
    bool GroupNotFound,
    bool TextShortened,
    IReadOnlyList<EmailImportSkippedFile> SkippedFiles) : IMailModel
{
    public static string TemplateName => "EmailImportConfirmation";
}

public sealed record EmailImportSkippedFile(string Name, string Reason);
