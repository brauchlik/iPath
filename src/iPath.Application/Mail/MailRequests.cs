using iPath.Domain.Common;

namespace iPath.Application.Mail;

// The input of one mail template. TemplateName names the template files (one per language) that render it.
public interface IMailModel
{
    static abstract string TemplateName { get; }
}

public static class MailLanguages
{
    public const string English = "en";
}

// The one way a command handler asks for a mail. The mail row is added to the handler's unit of work, so it is saved
// in the same transaction as the handler's other changes; the job worker is woken after the commit.
public interface IMailQueue
{
    Result<Guid, Error> Enqueue<TModel>(string? recipient, TModel model, string language = MailLanguages.English)
        where TModel : IMailModel;
}
