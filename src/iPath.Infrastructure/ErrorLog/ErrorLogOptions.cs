using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.ErrorLog;

// ERRLOG1: the caps that keep an error storm from filling the database. Section "ErrorLog": MaxRowsPerMinute (default 20, 1 to 600),
// QueueCapacity (default 1000, 10 to 100000), MaxRows (default 20000, 100 to 1000000). A value out of range or not a number means the default.
public sealed record ErrorLogOptions(int MaxRowsPerMinute, int QueueCapacity, int MaxRows = ErrorLogOptions.DefaultMaxRows)
{
    public const int DefaultMaxRowsPerMinute = 20;
    public const int DefaultQueueCapacity = 1000;

    // The same error (level, message, stack trace) within this long of the row that stored it only raises that row's Count.
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromMinutes(1);

    // At most this many rows are kept (the newest), whatever the retention days say: about 400 MB at the largest row. The writer trims the oldest
    // beyond it at most once a minute, the daily cleanup does the same.
    public const int DefaultMaxRows = 20_000;

    public static ErrorLogOptions Default { get; } = new(DefaultMaxRowsPerMinute, DefaultQueueCapacity);

    public static ErrorLogOptions FromConfiguration(IConfiguration configuration) => new(
        Read(configuration, "ErrorLog:MaxRowsPerMinute", 1, 600, DefaultMaxRowsPerMinute),
        Read(configuration, "ErrorLog:QueueCapacity", 10, 100_000, DefaultQueueCapacity),
        Read(configuration, "ErrorLog:MaxRows", 100, 1_000_000, DefaultMaxRows));

    private static int Read(IConfiguration configuration, string key, int min, int max, int fallback) =>
        int.TryParse(configuration[key], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value
            : fallback;
}
