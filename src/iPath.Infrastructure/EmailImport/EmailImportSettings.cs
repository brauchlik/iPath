using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.EmailImport;

// EmailImport:Enabled (default on; no mailbox is read until the admin saves one), EmailImport:IntervalMinutes (default 5), EmailImport:MaxMessagesPerRun (default
// 25: the rest waits for the next run, so a long run never starves the others).
public sealed record EmailImportSettings(bool Enabled, TimeSpan Interval, int MaxMessagesPerRun)
{
    public const int ListLimit = 2000;

    public static EmailImportSettings FromConfiguration(IConfiguration configuration)
    {
        var minutes = configuration.GetValue("EmailImport:IntervalMinutes", 5);
        var max = configuration.GetValue("EmailImport:MaxMessagesPerRun", 25);
        if (minutes is < 1 or > 1440 || max is < 1 or > 500)
        {
            throw new InvalidOperationException("'EmailImport:IntervalMinutes' must be 1 to 1440 and 'EmailImport:MaxMessagesPerRun' 1 to 500.");
        }

        return new EmailImportSettings(configuration.GetValue("EmailImport:Enabled", true), TimeSpan.FromMinutes(minutes), max);
    }
}
