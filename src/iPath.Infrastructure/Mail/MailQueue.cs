using System.Text.Json;
using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Mail;
using iPath.Infrastructure.Persistence;

namespace iPath.Infrastructure.Mail;

// Scoped: adds the mail row to the same AppDbContext the handler's other changes go to.
public sealed class MailQueue(AppDbContext db, IOperationClock clock) : IMailQueue
{
    public Result<Guid, Error> Enqueue<TModel>(string? recipient, TModel model, string language = MailLanguages.English)
        where TModel : IMailModel
    {
        var mail = MailMessage.Queue(
            Guid.CreateVersion7(clock.UtcNow),
            TModel.TemplateName,
            language,
            recipient,
            JsonSerializer.Serialize(model),
            clock.UtcNow);
        if (mail.IsFailure)
        {
            return mail.Error;
        }

        db.Add(mail.Value);
        return mail.Value.Id;
    }
}
