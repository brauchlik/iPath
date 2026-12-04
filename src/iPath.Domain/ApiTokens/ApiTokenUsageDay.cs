namespace iPath.Domain.ApiTokens;

// TOKEN3: how often an API token was used on one UTC day: requests read (GET, HEAD), written (any other method) and refused (401, 403, 429). One row per
// token and day (the key). Written in batches by ApiTokenUsageFlush from the in-memory counter, never by a request. Deleted with its token, and by the
// daily cleanup once older than RetentionDays.
public sealed class ApiTokenUsageDay
{
    public const int RetentionDays = 400;

    public Guid TokenId { get; set; }

    public DateOnly Day { get; set; }

    public int Reads { get; set; }

    public int Writes { get; set; }

    public int Refused { get; set; }
}
