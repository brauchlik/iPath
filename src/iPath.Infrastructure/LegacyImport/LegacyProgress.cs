using System.Diagnostics;
using System.Globalization;
using iPath.Domain.LegacyImport;

namespace iPath.Infrastructure.LegacyImport;

// PROG1: the progress lines of the long legacy import runs. Counts only: no names, no ids, no text.
public static class LegacyProgress
{
    public const int Every = 10;

    public const string Reading = "Reading groups from the old database, please wait...";

    public const string ReadingSince = "Reading the activity of the old database for --since, please wait...";

    public const string ReadingUsers = "Reading users from the old database, please wait...";

    public const string CountingCases = "Counting the cases of the selected groups, please wait...";

    public const string RebuildingCommunities = "Rebuilding the community memberships, please wait...";

    public sealed class GroupCounter(int total, string verb, Action<string>? sink)
    {
        private int done;

        public void Done()
        {
            done++;
            if (sink is not null && (done % Every == 0 || done == total))
            {
                sink($"{done} of {total} groups {verb}");
            }
        }
    }

    // The throttle's own time source (PROG2): the content import's TimeProvider also drives the report durations.
    public interface IClock
    {
        TimeSpan Elapsed { get; }
    }

    public sealed class StopwatchClock : IClock
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_start);
    }

    // PROG2: one line over the whole content run, a whole percentage of the selected cases, e.g. "Cases 35% (group 12, comments)".
    // Printed every EveryCases cases or Interval, whichever comes first, and only when the text changed; 100% only from Finish.
    // Percentages only, no counts, names or titles. Without a known total (0) nothing is printed.
    public sealed class CaseCounter(Action<string>? sink, IClock clock)
    {
        public const int EveryCases = 1000;

        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

        private long total;
        private long finished;
        private long printedAt;
        private TimeSpan printedTime = clock.Elapsed;
        private int group;
        private string? phase;
        private string? lastText;

        public void Begin(long totalCases) => total = totalCases;

        public void Group(int position)
        {
            group = position;
            phase = null;
        }

        public void Report(string? phaseName, long finishedCases)
        {
            phase = phaseName;
            finished = Math.Max(finished, Math.Min(finishedCases, total));
            if (sink is null || total <= 0)
            {
                return;
            }

            var text = Text(Math.Min(finished * 1000 / total, 999));
            if (text != lastText && (finished - printedAt >= EveryCases || clock.Elapsed - printedTime >= Interval))
            {
                Print(text);
            }
        }

        public void Finish()
        {
            if (sink is null || total <= 0)
            {
                return;
            }

            finished = total;
            phase = null;
            group = 0;
            var text = Text(1000);
            if (text != lastText)
            {
                Print(text);
            }
        }

        private void Print(string text)
        {
            lastText = text;
            printedAt = finished;
            printedTime = clock.Elapsed;
            sink!(text);
        }

        private string Text(long permille)
        {
            var shown = permille >= 1000 ? "100%" : permille >= 10
                ? string.Create(CultureInfo.InvariantCulture, $"{permille / 10}%")
                : string.Create(CultureInfo.InvariantCulture, $"{permille / 10}.{permille % 10}%");
            var where = group > 0 ? phase is null ? $" (group {group})" : $" (group {group}, {phase})" : string.Empty;
            return $"Cases {shown}{where}";
        }
    }

    // The group import reports its phase here (a scoped service); the content import hooks Sink for the group it runs.
    // Done of Total: the cases (images in the Images phase) of the group that the phase has finished.
    public sealed class PhaseProgress
    {
        public Action<LegacyImportPhase, int, int>? Sink { get; set; }

        public void Report(LegacyImportPhase phase, int done, int total) => Sink?.Invoke(phase, done, total);
    }
}
