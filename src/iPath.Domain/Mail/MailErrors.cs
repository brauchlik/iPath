using iPath.Domain.Common;

namespace iPath.Domain.Mail;

public static class MailErrors
{
    public static readonly Error InvalidRecipient =
        Error.Validation("Mail.InvalidRecipient", nameof(MailMessage.Recipient), "Recipient must be a single valid e-mail address.");

    public static readonly Error InvalidPage =
        Error.Validation("Mail.InvalidPage", "Page", "Page must be 1 or greater and page size between 1 and 200.");
}
