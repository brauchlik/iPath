using iPath.Domain.Common;
using iPath.Domain.Jobs;

namespace iPath.Domain.Mail;

// A mail is a job: the row is written in the transaction of the change that asks for it, and the mail job handler
// renders and sends it from the stored template inputs. The row is the record of what happened to it.
public sealed class MailMessage : Job
{
    public const int TemplateNameMaxLength = 100;
    public const int LanguageMaxLength = 10;
    public const int RecipientMaxLength = EmailAddress.MaxLength;
    public const int SubjectMaxLength = 500;

    private MailMessage(Guid id, string templateName, string language, string recipient, string model, DateTimeOffset nextAttemptOn)
        : base(id, nextAttemptOn)
    {
        TemplateName = templateName;
        Language = language;
        Recipient = recipient;
        Model = model;
    }

    public string TemplateName { get; private set; }

    public string Language { get; private set; }

    public string Recipient { get; private set; }

    // The template inputs as JSON; the job handler renders from them on every attempt. Emptied once the mail is
    // finished, so the links and tokens in it do not stay in the database until the cleanup.
    public string Model { get; private set; }

    // Known once the mail has been rendered for sending.
    public string? Subject { get; private set; }

    public static Result<MailMessage, Error> Queue(
        Guid id,
        string templateName,
        string language,
        string? recipient,
        string model,
        DateTimeOffset now)
    {
        var trimmed = recipient?.Trim();
        if (!EmailAddress.IsValid(trimmed))
        {
            return MailErrors.InvalidRecipient;
        }

        return new MailMessage(id, templateName, language, trimmed, model, now);
    }

    protected override void Finished() => Model = string.Empty;

    public void Rendered(string subject) => Subject = subject.Length <= SubjectMaxLength ? subject : subject[..SubjectMaxLength];
}
