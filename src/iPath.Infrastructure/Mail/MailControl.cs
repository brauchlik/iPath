using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Mail;

// M4: the SMTP password goes through Data Protection under its own purpose. A value that cannot be unprotected (the key ring is
// gone, the application name changed, the text is damaged) reads as null; nothing about the value reaches a log.
public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    public const string Purpose = "iPath.Mail.SmtpPassword.v1";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public string Protect(string secret) => _protector.Protect(secret);

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}

// P3: set-based, so the retry waits are dropped without loading rows; the worker is woken afterwards (the update is already committed).
public sealed class MailQueueControl(AppDbContext db, JobWakeUp wakeUp, TimeProvider time, ICurrentUser currentUser) : IMailQueueControl
{
    public async Task<int> MakeQueuedMailDueAsync(CancellationToken ct)
    {
        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        var actor = currentUser.UserId;
        var due = await db.MailMessages
            .Where(m => m.Status == JobStatus.Queued && m.NextAttemptOn > now)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.NextAttemptOn, now)
                    .SetProperty(m => m.ModifiedOn, now)
                    .SetProperty(m => m.ModifiedBy, actor)
                    .SetProperty(m => m.Version, m => m.Version + 1),
                ct);
        wakeUp.WakeUp([typeof(MailMessage)]);
        return due;
    }
}

// B2: the suspension is saved in a scope of its own, because the job worker discards what a failing attempt's scope changed.
public sealed class BounceSuspension(IServiceScopeFactory scopes, ILogger<BounceSuspension> logger) : IBounceSuspension
{
    public async Task SuspendAsync(string recipient, string code, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IOperationClock>();
        var normalized = recipient.Trim().ToUpperInvariant();
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, ct);
        if (user is null || !user.SuspendAlerts(code, clock.UtcNow))
        {
            return;
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Alerts of user {UserId} suspended: the mail server says the address does not exist ({Code})", user.Id, code);
    }
}
