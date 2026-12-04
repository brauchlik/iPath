using System.Globalization;

namespace iPath.Domain.Common;

// The client's version token of a settings aggregate (X12). Group and Community have a Version counter; rows without one (the
// profile, the system settings) use their ModifiedOn: milliseconds, because that is the finest step every database keeps (Postgres
// microseconds, the Sqlite binary converter 100 microseconds, both cut off, never rounded), so the token computed before the save equals
// the one read after it. As a decimal string, so it never meets a JavaScript number limit. "0": the row does not exist yet. Two saves of
// one row in the same millisecond share a token; two people clicking Save that close together is not a case worth a column.
public static class VersionToken
{
    public static string Of(DateTimeOffset modifiedOn) => (modifiedOn.UtcTicks / TimeSpan.TicksPerMillisecond).ToString(CultureInfo.InvariantCulture);
}

public static class ConcurrencyErrors
{
    public static readonly Error Stale = Error.Conflict(
        "Conflict.Concurrency",
        "This was changed by someone else since you opened it. Reload and try again.");

    public static readonly Error VersionRequired = Error.Validation(
        "Settings.VersionRequired",
        "version",
        "The version you opened this with is required.");
}
