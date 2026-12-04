using iPath.Application.Jobs;
using iPath.Domain.Mail;
using Microsoft.Extensions.Logging;

namespace iPath.Application.Mail;

public sealed class SendMailJobHandler(IMailRenderer renderer, IOutboundMail outbound, IBounceSuspension bounces, ILogger<SendMailJobHandler> logger) : IJobHandler<MailMessage>
{
    public async Task ExecuteAsync(MailMessage mail, CancellationToken ct)
    {
        var rendered = await renderer.RenderAsync(mail.TemplateName, mail.Language, mail.Model, ct);
        mail.Rendered(rendered.Subject);
        try
        {
            await outbound.SendAsync(new OutgoingMail(mail.Id, mail.Recipient, rendered.Subject, rendered.HtmlBody, rendered.TextBody), ct);
        }
        catch (MailRejectedException ex) when (ex.AddressDoesNotExist)
        {
            try
            {
                await bounces.SuspendAsync(mail.Recipient, ex.EnhancedCode!, ct);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                logger.LogWarning("Suspending the alerts of a bounced address failed with {ExceptionType}", failure.GetType().Name);
            }

            throw;
        }
    }
}
