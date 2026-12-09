using iPath.Application.Mail;
using iPath.Domain.Communities;
using iPath.Infrastructure.Persistence;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Mail;

public sealed record OutgoingTransport(
    string Host,
    int Port,
    SecureSocketOptions Security,
    string? UserName,
    string? Password,
    string FromAddress,
    string? FromName,
    string? ReplyTo,
    TimeSpan Timeout)
{
    // The generated print of a record would list the password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Host = ").Append(Host).Append(", Port = ").Append(Port).Append(", Security = ").Append(Security);
        return true;
    }
}

// Paused: the sending pause of the system settings (P1). Transport: null when nothing can send (Source None).
public sealed record MailRoute(MailSource Source, OutgoingTransport? Transport, bool Paused)
{
    public bool MaySend => !Paused && Transport is not null;
}

// M7: decided on every call from the system settings, else the Mail:* configuration; the sender and the worker's gate read it per mail.
// M6: a stored password that cannot be unprotected (the key ring is gone) means "not configured", never a send with a wrong password.
public sealed class OutgoingMailSource(
    IServiceScopeFactory scopes,
    MailSettings configured,
    ISecretProtector protector,
    ILogger<OutgoingMailSource> logger) : IMailConfiguration
{
    private int _warned;

    public bool ConfigurationIsSet => configured.IsConfigured;

    public async Task<MailSource> SourceAsync(CancellationToken ct) => (await ResolveAsync(ct)).Source;

    public async Task<MailRoute> ResolveAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return Decide(row);
    }

    // SETSRC1: the admin page asks the same decision (Decide) for its read-only "in force" box; the password never leaves it, only whether there is one.
    public MailEffective Describe(SystemSettings? row)
    {
        var route = Decide(row);
        if (route.Transport is not { } t)
        {
            return MailEffective.NotConfigured;
        }

        return new MailEffective(
            route.Source,
            t.Host,
            t.Port,
            t.Security switch
            {
                SecureSocketOptions.None => nameof(MailSecurity.None),
                SecureSocketOptions.StartTls => nameof(MailSecurity.StartTls),
                SecureSocketOptions.SslOnConnect => nameof(MailSecurity.Tls),
                _ => nameof(MailSecurity.Auto),
            },
            t.UserName,
            t.FromAddress,
            t.FromName,
            t.ReplyTo,
            !string.IsNullOrEmpty(t.Password));
    }

    private MailRoute Decide(SystemSettings? row)
    {
        var settings = row?.Settings;
        var paused = settings?.SendingPausedOn is not null;
        if (settings?.MailHost is { } host)
        {
            string? password = null;
            if (settings.MailPasswordProtected is { } stored)
            {
                password = protector.Unprotect(stored);
                if (password is null)
                {
                    if (Interlocked.Exchange(ref _warned, 1) == 0)
                    {
                        logger.LogWarning("The stored outgoing mail password cannot be read (the Data Protection key ring changed); outgoing mail stays queued until it is entered again");
                    }

                    return new MailRoute(MailSource.None, null, paused);
                }
            }

            Interlocked.Exchange(ref _warned, 0);
            return new MailRoute(
                MailSource.Settings,
                new OutgoingTransport(
                    host,
                    settings.MailPort ?? 25,
                    Map(settings.MailSecurity ?? MailSecurity.Auto),
                    settings.MailUserName,
                    password,
                    settings.MailFromAddress!,
                    settings.MailFromName,
                    settings.MailReplyTo,
                    configured.Timeout),
                paused);
        }

        return configured.IsConfigured
            ? new MailRoute(
                MailSource.Configuration,
                new OutgoingTransport(configured.Host, configured.Port, configured.Security, configured.Username, configured.Password, configured.SenderAddress, configured.SenderName, null, configured.Timeout),
                paused)
            : new MailRoute(MailSource.None, null, paused);
    }

    private static SecureSocketOptions Map(MailSecurity security) => security switch
    {
        MailSecurity.None => SecureSocketOptions.None,
        MailSecurity.StartTls => SecureSocketOptions.StartTls,
        MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
        _ => SecureSocketOptions.Auto,
    };
}

// The worker's gate for the mail queue (P2): a mail is taken only while sending is not paused and a sender is set up.
internal sealed class MailSendGate(OutgoingMailSource source)
{
    public async Task<bool> MaySendAsync(CancellationToken ct) => (await source.ResolveAsync(ct)).MaySend;
}
