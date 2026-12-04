using System.Text.RegularExpressions;
using iPath.Application.Mail;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace iPath.Infrastructure.Mail;

// Sends with the values of OutgoingMailSource, read for every mail, so a saved change counts from the next one.
// No protocol logger is ever attached to the client: it would write the sign-in and the recipients.
public sealed partial class SmtpOutboundMail(OutgoingMailSource source, ILogger<SmtpOutboundMail> logger) : IOutboundMail
{
    private const int FirstPermanentStatusCode = 500;

    public async Task SendAsync(OutgoingMail mail, CancellationToken ct)
    {
        var transport = (await source.ResolveAsync(ct)).Transport
            ?? throw new InvalidOperationException("No outgoing mail server is set up.");
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress(transport.FromName, transport.FromAddress));
        if (transport.ReplyTo is { } replyTo)
        {
            message.ReplyTo.Add(MailboxAddress.Parse(replyTo));
        }

        message.To.Add(MailboxAddress.Parse(mail.Recipient));
        message.Subject = mail.Subject;
        message.Body = new BodyBuilder { HtmlBody = mail.HtmlBody, TextBody = mail.TextBody }.ToMessageBody();

        using var client = new SmtpClient { Timeout = (int)transport.Timeout.TotalMilliseconds };
        try
        {
            await client.ConnectAsync(transport.Host, transport.Port, transport.Security, ct);
            if (!string.IsNullOrEmpty(transport.UserName))
            {
                await client.AuthenticateAsync(transport.UserName, transport.Password ?? string.Empty, ct);
            }

            await client.SendAsync(message, ct);
            await client.DisconnectAsync(quit: true, ct);
        }
        catch (SmtpCommandException ex)
        {
            // Rethrown without the server's text, which may contain the recipient address; only its enhanced status (5.1.1) is kept.
            var status = (int)ex.StatusCode;
            throw status >= FirstPermanentStatusCode
                ? new MailRejectedException(status, ex.ErrorCode.ToString(), EnhancedStatus(ex.Message))
                : new MailDeliveryException(status, ex.ErrorCode.ToString());
        }

        logger.LogInformation("Mail {MailId} delivered to the SMTP server", mail.MailId);
    }

    public static string? EnhancedStatus(string? serverText) =>
        serverText is null ? null : EnhancedStatusPattern().Match(serverText) is { Success: true } match ? match.Value : null;

    // Not inside a word or an address that the server echoed (user5.1.1@host).
    [GeneratedRegex(@"(?<![\w.@-])5\.\d{1,3}\.\d{1,3}(?![\w@-]|\.\d)")]
    private static partial Regex EnhancedStatusPattern();
}
