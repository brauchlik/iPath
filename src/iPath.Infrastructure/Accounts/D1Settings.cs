using System.Globalization;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Domain.Communities;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Accounts;

// D1's settings, read once at startup; a value out of range stops the host instead of being ignored.
public static class D1Settings
{
    public static SignInThrottleSettings SignInThrottle(IConfiguration configuration)
    {
        var section = configuration.GetSection(SignInThrottleSettings.SectionName);
        var d = SignInThrottleSettings.Defaults;
        var settings = new SignInThrottleSettings(
            section.GetValue(nameof(d.SlowAfter), d.SlowAfter),
            section.GetValue(nameof(d.BlockAfter), d.BlockAfter),
            section.GetValue(nameof(d.Window), d.Window),
            section.GetValue(nameof(d.BlockDuration), d.BlockDuration),
            section.GetValue(nameof(d.Delay), d.Delay),
            section.GetValue(nameof(d.MaxDelay), d.MaxDelay));
        var maxDelay = TimeSpan.FromSeconds(30);
        return settings.SlowAfter > 0
            && settings.BlockAfter > 0
            && settings.Window > TimeSpan.Zero
            && settings.BlockDuration > TimeSpan.Zero
            && settings.Delay >= TimeSpan.Zero && settings.Delay <= maxDelay
            && settings.MaxDelay >= TimeSpan.Zero && settings.MaxDelay <= maxDelay
            ? settings
            : throw new InvalidOperationException(
                $"'{SignInThrottleSettings.SectionName}': SlowAfter and BlockAfter must be positive, Window and BlockDuration longer than zero, Delay and MaxDelay between 0 and 30 seconds.");
    }

    public static CommentSettings Comments(IConfiguration configuration)
    {
        var grace = configuration.GetValue(CommentSettings.GraceTimeKey, CommentSettings.DefaultGraceTime);
        return grace >= TimeSpan.Zero && grace <= TimeSpan.FromMinutes(Community.CommentGraceMaxMinutes)
            ? new CommentSettings(grace)
            : throw new InvalidOperationException($"'{CommentSettings.GraceTimeKey}' must be between zero and a week.");
    }

    public static CaseListSettings CaseList(IConfiguration configuration)
    {
        var raw = configuration[CaseListSettings.NewWindowDaysKey];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return CaseListSettings.Default;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days))
        {
            throw new InvalidOperationException($"'{CaseListSettings.NewWindowDaysKey}' must be a whole number of days.");
        }

        if (days <= 0)
        {
            return CaseListSettings.Default;
        }

        return days <= CaseListSettings.MaxNewWindowDays
            ? new CaseListSettings(days)
            : throw new InvalidOperationException($"'{CaseListSettings.NewWindowDaysKey}' must be at most {CaseListSettings.MaxNewWindowDays} days.");
    }

    public static DraftTrashSettings DraftTrash(IConfiguration configuration)
    {
        var after = configuration.GetValue(DraftTrashSettings.TrashAfterKey, DraftTrashSettings.DefaultTrashAfter);
        return after >= TimeSpan.FromDays(1)
            ? new DraftTrashSettings(after)
            : throw new InvalidOperationException($"'{DraftTrashSettings.TrashAfterKey}' must be at least one day.");
    }
}

// "Drafts:TrashAfter": how long a draft may stay untouched before the daily sweep moves it to the trash.
public sealed record DraftTrashSettings(TimeSpan TrashAfter)
{
    public const string TrashAfterKey = "Drafts:TrashAfter";
    public static readonly TimeSpan DefaultTrashAfter = TimeSpan.FromDays(30);
}
