using System.Collections.Concurrent;
using iPath.Application.Accounts;
using iPath.Infrastructure.ApiTokens;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Accounts;

// ADMIN2FA1. Authentication:TwoFactorVerifiedMaxAge (default 12 hours): a verified session is verified for at most this long, however active it is.
// RateLimiting:TwoFactorFailures:{PermitLimit,Window} (default 5 in 15 minutes): wrong codes of one account before its checks pause.
public sealed record TwoFactorSettings(TimeSpan VerifiedMaxAge, int FailureLimit, TimeSpan FailureWindow)
{
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromHours(12);

    public static TwoFactorSettings FromConfiguration(IConfiguration configuration)
    {
        var maxAge = configuration.GetValue("Authentication:TwoFactorVerifiedMaxAge", DefaultMaxAge);
        if (maxAge < TimeSpan.FromMinutes(5) || maxAge > TimeSpan.FromDays(7))
        {
            throw new InvalidOperationException("'Authentication:TwoFactorVerifiedMaxAge' must be between 5 minutes and 7 days.");
        }

        var failures = configuration.GetSection("RateLimiting:TwoFactorFailures");
        return new(maxAge, failures.GetValue("PermitLimit", 5), failures.GetValue("Window", TimeSpan.FromMinutes(15)));
    }
}

// A key ring purpose of its own, so the mail password's protector cannot open a secret and the other way round.
public sealed class TotpSecretProtector(IDataProtectionProvider provider) : ITotpSecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("iPath.TwoFactor.Secret");

    public string Protect(string secret) => _protector.Protect(secret);

    public string Unprotect(string protectedSecret) => _protector.Unprotect(protectedSecret);
}

public sealed class TwoFactorThrottle(TwoFactorSettings settings, TimeProvider time) : FailureThrottle(settings.FailureLimit, settings.FailureWindow, time), ITwoFactorThrottle
{
    public int Limit => PermitLimit;

    public TimeSpan? RetryAfter(Guid userId) => RetryAfter(userId.ToString());

    public int RecordFailure(Guid userId) => RecordFailure(userId.ToString());
}

public sealed class TwoFactorSessions(TwoFactorSettings settings) : ITwoFactorSessions
{
    private sealed record Verified(Guid UserId, Guid EnrolmentId, string Stamp, DateTimeOffset At);

    private readonly ConcurrentDictionary<string, Verified> _marks = new();

    public TimeSpan MaxAge => settings.VerifiedMaxAge;

    public void Mark(string sessionId, Guid userId, Guid enrolmentId, string stamp, DateTimeOffset now)
    {
        foreach (var old in _marks.Where(m => now - m.Value.At >= MaxAge).Select(m => m.Key).ToList())
        {
            _marks.TryRemove(old, out _);
        }

        _marks[sessionId] = new Verified(userId, enrolmentId, stamp, now);
    }

    public DateTimeOffset? VerifiedAt(string sessionId, Guid userId, Guid enrolmentId, string stamp, DateTimeOffset now)
    {
        if (!_marks.TryGetValue(sessionId, out var mark))
        {
            return null;
        }

        if (now - mark.At >= MaxAge)
        {
            _marks.TryRemove(sessionId, out _);
            return null;
        }

        return mark.UserId == userId && mark.EnrolmentId == enrolmentId && mark.Stamp == stamp ? mark.At : null;
    }

    public void End(string sessionId) => _marks.TryRemove(sessionId, out _);

    public void EndAllOf(Guid userId)
    {
        foreach (var key in _marks.Where(m => m.Value.UserId == userId).Select(m => m.Key).ToList())
        {
            _marks.TryRemove(key, out _);
        }
    }
}
