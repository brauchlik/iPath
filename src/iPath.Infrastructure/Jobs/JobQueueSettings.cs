using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Jobs;

// The settings of one job type, from "Jobs:{Name}". A job gets RetryDelays.Count + 1 attempts, then it is failed.
// Timeout bounds one attempt; the lease is renewed every Lease / 3 while the attempt runs.
public sealed record JobQueueSettings(
    string Name,
    TimeSpan PollInterval,
    TimeSpan Lease,
    TimeSpan Timeout,
    IReadOnlyList<TimeSpan> RetryDelays,
    int RetentionDays,
    int Workers)
{
    public const string SectionName = "Jobs";

    public TimeSpan Retention => TimeSpan.FromDays(RetentionDays);

    public TimeSpan Heartbeat => Lease / 3;

    public static JobQueueSettings FromConfiguration(IConfiguration configuration, JobQueueSettings defaults)
    {
        var section = configuration.GetSection(SectionName).GetSection(defaults.Name);
        var settings = defaults with
        {
            PollInterval = section.GetValue(nameof(PollInterval), defaults.PollInterval),
            Lease = section.GetValue(nameof(Lease), defaults.Lease),
            Timeout = section.GetValue(nameof(Timeout), defaults.Timeout),
            RetryDelays = section.GetSection(nameof(RetryDelays)).Get<TimeSpan[]>() ?? defaults.RetryDelays,
            RetentionDays = section.GetValue(nameof(RetentionDays), defaults.RetentionDays),
            Workers = section.GetValue(nameof(Workers), defaults.Workers),
        };

        if (settings.PollInterval <= TimeSpan.Zero || settings.Lease <= TimeSpan.Zero || settings.Timeout <= TimeSpan.Zero || settings.RetentionDays < 1 || settings.Workers < 1)
        {
            throw new InvalidOperationException(
                $"'{SectionName}:{defaults.Name}' needs a positive PollInterval, Lease and Timeout, RetentionDays >= 1 and Workers >= 1.");
        }

        return settings;
    }
}
