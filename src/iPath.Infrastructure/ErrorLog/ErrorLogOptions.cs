using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.ErrorLog;

// ERRLOG1: the caps that keep an error storm from filling the database. Section "ErrorLog": MaxRowsPerMinute (default 20, 1 to 600),
// QueueCapacity (default 1000, 10 to 100000). A value out of range or not a number means the default.
public sealed record ErrorLogOptions(int MaxRowsPerMinute, int QueueCapacity)
{
    public const int DefaultMaxRowsPerMinute = 20;
    public const int DefaultQueueCapacity = 1000;

    // The same error (level, message, stack trace) within this long of the row that stored it only raises that row's Count.
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromMinutes(1);

    // The cleanup keeps at most this many rows (the newest), whatever the retention days say.
    public const int MaxRows = 100_000;

    public static ErrorLogOptions Default { get; } = new(DefaultMaxRowsPerMinute, DefaultQueueCapacity);

    public static ErrorLogOptions FromConfiguration(IConfiguration configuration) => new(
        Read(configuration, "ErrorLog:MaxRowsPerMinute", 1, 600, DefaultMaxRowsPerMinute),
        Read(configuration, "ErrorLog:QueueCapacity", 10, 100_000, DefaultQueueCapacity));

    private static int Read(IConfiguration configuration, string key, int min, int max, int fallback) =>
        int.TryParse(configuration[key], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value
            : fallback;
}
