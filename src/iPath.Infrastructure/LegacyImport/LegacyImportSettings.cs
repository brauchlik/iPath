using System.Globalization;
using iPath.Application.Abstractions;
using iPath.Application.LegacyImport;
using iPath.Infrastructure.Jobs;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.LegacyImport;

// "LegacyImport": where the legacy users come from, and the takeover window. The connection string is a secret (user
// secrets or the environment, "ConnectionStrings:LegacyIPath"), never in a committed file. Without GoLive the window is
// open and the daily cleanup leaves imported accounts alone.
public sealed record LegacyImportSettings(string? ConnectionString, DateTimeOffset? GoLive, int TakeoverWindowMonths) : ILegacyTakeoverWindow
{
    public const string SectionName = "LegacyImport";
    public const string ConnectionStringName = "LegacyIPath";
    public const int DefaultTakeoverWindowMonths = 6;

    public DateTimeOffset? TakeoverWindowEnd => GoLive?.AddMonths(TakeoverWindowMonths);

    public bool IsOpen(DateTimeOffset now) => TakeoverWindowEnd is not { } end || now < end;

    public static LegacyImportSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var goLive = section["GoLive"] is { Length: > 0 } text
            ? DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed.ToUniversalTime()
                : throw new InvalidOperationException($"'{SectionName}:GoLive' must be a date, e.g. 2027-03-01.")
            : (DateTimeOffset?)null;
        var months = section.GetValue("TakeoverWindowMonths", DefaultTakeoverWindowMonths);
        if (months < 1)
        {
            throw new InvalidOperationException($"'{SectionName}:TakeoverWindowMonths' must be at least 1.");
        }

        return new LegacyImportSettings(configuration.GetConnectionString(ConnectionStringName), goLive, months);
    }
}

// The content import's configuration: The maintainer's home-community mapping and the default community's name (both decisions,
// never in the repository), the legacy server's time zone (its DATETIME columns are local time), the batch sizes and
// the job's queue settings.
public static class LegacyContentSettings
{
    public const string DefaultTimeZone = "Europe/Zurich";

    public static readonly JobQueueSettings QueueDefaults = new(
        Name: "LegacyImport",
        PollInterval: TimeSpan.FromSeconds(30),
        Lease: TimeSpan.FromMinutes(5),
        Timeout: TimeSpan.FromHours(24),
        RetryDelays: [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1)],
        RetentionDays: 365,
        Workers: 1);

    public static LegacyImportOptions Options(IConfiguration configuration)
    {
        var section = configuration.GetSection(LegacyImportSettings.SectionName);
        var mapping = new Dictionary<int, int>();
        foreach (var entry in section.GetSection("HomeCommunityByGroup").GetChildren())
        {
            if (!int.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var group)
                || !int.TryParse(entry.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var community))
            {
                throw new InvalidOperationException(
                    $"'{LegacyImportSettings.SectionName}:HomeCommunityByGroup' maps legacy group ids to legacy community ids (numbers only).");
            }

            mapping[group] = community;
        }

        var name = section["DefaultCommunityName"] is { Length: > 0 } configured ? configured.Trim() : LegacyImportOptions.DefaultName;
        return new LegacyImportOptions(mapping, name);
    }

    // I1: "LegacyImport:Structure:Groups", the legacy group ids the structure import takes (user secrets); empty takes every
    // group with a case.
    public static LegacyStructureSettings Structure(IConfiguration configuration)
    {
        var groups = new List<int>();
        foreach (var entry in configuration.GetSection(LegacyImportSettings.SectionName).GetSection("Structure:Groups").GetChildren())
        {
            if (!int.TryParse(entry.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                throw new InvalidOperationException($"'{LegacyImportSettings.SectionName}:Structure:Groups' lists legacy group ids (numbers only).");
            }

            groups.Add(id);
        }

        return new LegacyStructureSettings(groups.Distinct().Order().ToList());
    }

    public static TimeZoneInfo TimeZone(IConfiguration configuration) =>
        TimeZoneInfo.FindSystemTimeZoneById(configuration.GetSection(LegacyImportSettings.SectionName)["TimeZone"] is { Length: > 0 } id ? id : DefaultTimeZone);

    public static LegacyImportBatchSizes BatchSizes(IConfiguration configuration)
    {
        var section = configuration.GetSection(LegacyImportSettings.SectionName).GetSection("BatchSize");
        var defaults = LegacyImportBatchSizes.Default;
        var sizes = new LegacyImportBatchSizes(
            section.GetValue("Members", defaults.Members),
            section.GetValue("Cases", defaults.Cases),
            section.GetValue("Images", defaults.Images));
        return sizes is { Members: > 0, Cases: > 0, Images: > 0 }
            ? sizes
            : throw new InvalidOperationException($"'{LegacyImportSettings.SectionName}:BatchSize' values must be positive.");
    }
}

public sealed record LegacyStructureSettings(IReadOnlyList<int> Groups);
