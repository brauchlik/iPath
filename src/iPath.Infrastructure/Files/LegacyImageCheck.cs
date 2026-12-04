using System.Globalization;
using System.Text;
using iPath.Domain.Cases;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

public sealed record LegacyImageCheckRequest(bool Estimate, bool Sniff, bool Recheck, bool ByGroup, int Concurrency = LegacyImageCheck.DefaultConcurrency);

public sealed record LegacyImageGroupLine(string Group, IReadOnlyDictionary<LegacyImageStatus, int> Counts);

// Counts only. This run: Rows looked at, and what they became (OnShare, Missing, NeedsConversion). Odd files, all counted inside those:
// Empty (a zero-byte file, becomes Missing), TooLarge (over what the serving path decodes, NeedsConversion), Unrecognized (--sniff:
// not an image type, NeedsConversion). Corrected: content types changed by --sniff. Unreadable: rows left as they were because
// a folder or a file could not be read this time (a re-run tries again). Totals: every status in the database now.
public sealed record LegacyImageCheckReport(
    bool Estimate,
    int Directories,
    int Rows,
    int OnShare,
    int Missing,
    int NeedsConversion,
    int Empty,
    int TooLarge,
    int Unrecognized,
    int Corrected,
    int Unreadable,
    bool Stopped,
    IReadOnlyDictionary<LegacyImageStatus, int> Totals,
    IReadOnlyList<LegacyImageGroupLine> Groups)
{
    // The share's root could not be reached any more during the run: the run stopped and no row was marked Missing because of it.
    public bool ShareLost { get; init; }

    // The import lock was lost during the run (its database connection ended): the run stopped.
    public bool LockLost { get; init; }

    // FILES1: the database's statuses per kind of document (Image, Wsi, File), ids and counts only.
    public IReadOnlyDictionary<CaseDocumentKind, IReadOnlyDictionary<LegacyImageStatus, int>> Kinds { get; init; } =
        new Dictionary<CaseDocumentKind, IReadOnlyDictionary<LegacyImageStatus, int>>();

    public string ToText()
    {
        var text = new StringBuilder();
        text.AppendLine(Estimate ? "Estimate (nothing written):" : "This run:");
        text.AppendLine($"  folders {Directories}, rows {Rows}: on share {OnShare}, missing {Missing}, needs conversion {NeedsConversion}");
        text.AppendLine($"  odd files: empty {Empty}, too large {TooLarge}, not an image {Unrecognized}; content types corrected {Corrected}");
        text.AppendLine($"  left as they were because a folder or file could not be read: {Unreadable}");
        if (ShareLost)
        {
            text.AppendLine("  the legacy image folder could not be reached any more: the run stopped, nothing was marked missing because of it");
        }

        if (LockLost)
        {
            text.AppendLine("  the import lock was lost (its database connection ended): the run stopped; check that no other import is running");
        }

        if (Stopped)
        {
            text.AppendLine("  stopped before the end: run the command again to continue");
        }

        text.AppendLine("Database now:");
        text.AppendLine("  " + Describe(Totals));
        foreach (var (kind, counts) in Kinds.OrderBy(k => k.Key))
        {
            text.AppendLine($"  {kind}: {Describe(counts)}");
        }

        foreach (var group in Groups)
        {
            text.AppendLine($"  group {group.Group}: {Describe(group.Counts)}");
        }

        return text.ToString().TrimEnd();
    }

    private static string Describe(IReadOnlyDictionary<LegacyImageStatus, int> counts) =>
        string.Join(", ", Enum.GetValues<LegacyImageStatus>().Select(s => $"{s} {counts.GetValueOrDefault(s)}")) + $", total {counts.Values.Sum()}";
}

// IMG1: matches the placeholders the import made against the old image share (the PHP data folder, served read-only). Each
// {dir} folder is listed once (name and size only) and its rows are matched by legacy id; rows move to OnShare (profile, key
// and size set), Missing, or NeedsConversion, in batches. Resumable (only NotChecked rows unless Recheck). The share is a slow
// network folder: a bounded number of folders are worked on at a time, database writes are one at a time. Nothing but ids and
// counts reaches the output or the log; a bad folder or file is counted, never fatal. The share is only ever read.
public sealed class LegacyImageCheck(IServiceScopeFactory scopes, FileSettings settings, ILogger<LegacyImageCheck> logger)
{
    public const int DefaultConcurrency = 4;
    public const int MaxConcurrency = 16;
    private const int BatchSize = 500;
    private const int ProgressEvery = 25;

    public bool IsConfigured => settings.LegacyImagesFolder is not null;

    public bool ShareExists => settings.LegacyImagesFolder is { } folder && Directory.Exists(folder);

    private sealed class Row
    {
        public required CaseImage Image { get; init; }

        public CaseDocumentKind Kind { get; init; }

        public int LegacyId { get; init; }
    }

    private sealed class Tally
    {
        public int Rows, OnShare, Missing, NeedsConversion, Empty, TooLarge, Unrecognized, Corrected, Unreadable;
    }

    public async Task<LegacyImageCheckReport> RunAsync(LegacyImageCheckRequest request, Action<string> progress, CancellationToken ct, IImportLockHandle? held = null)
    {
        var root = settings.LegacyImagesFolder ?? throw new InvalidOperationException("The legacy image folder is not configured.");
        var concurrency = Math.Clamp(request.Concurrency, 1, MaxConcurrency);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var folders = await Candidates(db, request.Recheck).Select(r => r.LegacyId / 1000).Distinct().OrderBy(d => d).ToListAsync(ct);
        progress($"{folders.Count} folders to check");

        var total = new Tally();
        var gate = new SemaphoreSlim(1, 1);
        var done = 0;
        var stopped = false;
        var shareLost = false;
        var lockLost = false;
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await Parallel.ForEachAsync(folders, new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = run.Token }, async (folder, token) =>
            {
                if (held is { IsHeld: false })
                {
                    lockLost = true;
                    await run.CancelAsync();
                    return;
                }

                var tally = await CheckFolderAsync(root, folder, request, gate, token);
                if (tally.Unreadable > 0 && !Directory.Exists(root))
                {
                    shareLost = true;
                    await run.CancelAsync();
                }

                lock (total)
                {
                    Merge(total, tally);
                    if (Interlocked.Increment(ref done) % ProgressEvery == 0)
                    {
                        progress($"{done} of {folders.Count} folders checked");
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
            stopped = true;
        }

        progress($"{done} of {folders.Count} folders checked");
        logger.LogInformation(
            "Legacy image check: {Folders} folders, {Rows} rows, {OnShare} on share, {Missing} missing, {NeedsConversion} need conversion, {Unreadable} left as they were",
            done, total.Rows, total.OnShare, total.Missing, total.NeedsConversion, total.Unreadable);
        var (totals, groups) = await StatisticsAsync(db, request.ByGroup);
        return new LegacyImageCheckReport(
            request.Estimate, done, total.Rows, total.OnShare, total.Missing, total.NeedsConversion, total.Empty, total.TooLarge,
            total.Unrecognized, total.Corrected, total.Unreadable, stopped || shareLost || lockLost, totals, groups)
        {
            ShareLost = shareLost,
            LockLost = lockLost,
            Kinds = await KindStatisticsAsync(db),
        };
    }

    private static IQueryable<Row> Candidates(AppDbContext db, bool recheck) =>
        db.CaseImages
            .Join(db.CaseDocuments.Where(d => d.LegacyId != null), i => i.Id, d => d.Id, (i, d) => new { Image = i, d.Kind, LegacyId = d.LegacyId!.Value })
            .Where(x => x.Image.ContentHash == null
                && (recheck
                    ? x.Image.ImportStatus != null && x.Image.ImportStatus != LegacyImageStatus.Moved
                    : x.Image.ImportStatus == LegacyImageStatus.NotChecked))
            .Select(x => new Row { Image = x.Image, Kind = x.Kind, LegacyId = x.LegacyId });

    private async Task<Tally> CheckFolderAsync(string root, int folder, LegacyImageCheckRequest request, SemaphoreSlim gate, CancellationToken ct)
    {
        var tally = new Tally();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var low = folder * 1000;
        var high = low + 999;
        List<Row> rows;
        await gate.WaitAsync(ct);
        try
        {
            rows = await Candidates(db, request.Recheck).Where(r => r.LegacyId >= low && r.LegacyId <= high).ToListAsync(ct);
        }
        finally
        {
            gate.Release();
        }

        tally.Rows = rows.Count;
        var listing = List(root, Path.Combine(root, folder.ToString(CultureInfo.InvariantCulture)));
        if (listing is null)
        {
            tally.Unreadable = rows.Count;
            return tally;
        }

        var decisions = new List<(Row Row, Decision Decision)>(rows.Count);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            decisions.Add((row, await DecideAsync(root, folder, row, listing, request.Sniff, tally, ct)));
        }

        foreach (var chunk in decisions.Where(d => d.Decision.Outcome != Outcome.Unreadable).Chunk(BatchSize))
        {
            foreach (var (row, decision) in chunk)
            {
                tally.Corrected += decision.SniffedType is { } sniffed && sniffed != row.Image.ContentType ? 1 : 0;
                Apply(row.Image, row.Kind, row.LegacyId, decision, request.Estimate);
                Count(tally, decision);
            }

            if (!request.Estimate)
            {
                await gate.WaitAsync(ct);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                finally
                {
                    gate.Release();
                }
            }
        }

        return tally;
    }

    private enum Outcome
    {
        OnShare,
        Missing,
        NeedsConversion,
        Unreadable,
    }

    private sealed record Decision(Outcome Outcome, long Size, string? SniffedType, bool Empty, bool TooLarge, bool Unrecognized);

    private static async Task<Decision> DecideAsync(string root, int folder, Row row, Dictionary<int, long> listing, bool sniff, Tally tally, CancellationToken ct)
    {
        if (!listing.TryGetValue(row.LegacyId, out var size))
        {
            return new Decision(Outcome.Missing, 0, null, false, false, false);
        }

        if (size == 0)
        {
            return new Decision(Outcome.Missing, 0, null, true, false, false);
        }

        var isImage = row.Kind == CaseDocumentKind.Image;
        if (isImage && size > MagickSetup.MaxOriginalBytes)
        {
            return new Decision(Outcome.NeedsConversion, size, null, false, true, false);
        }

        if (!sniff || row.Kind is not (CaseDocumentKind.Image or CaseDocumentKind.File))
        {
            return new Decision(Outcome.OnShare, size, null, false, false, false);
        }

        var header = await ReadHeaderAsync(Path.Combine(root, folder.ToString(CultureInfo.InvariantCulture), $"{row.LegacyId.ToString(CultureInfo.InvariantCulture)}{LegacyImageKeys.FileSuffix}"), ct);
        if (header is null)
        {
            tally.Unreadable++;
            return new Decision(Outcome.Unreadable, size, null, false, false, false);
        }

        if (!isImage)
        {
            return new Decision(Outcome.OnShare, size, CaseImage.SniffLegacyFileContentType(header), false, false, false);
        }

        return CaseImage.SniffContentType(header) is { } type
            ? new Decision(Outcome.OnShare, size, type, false, false, false)
            : new Decision(Outcome.NeedsConversion, size, null, false, false, true);
    }

    private static void Apply(CaseImage image, CaseDocumentKind kind, int legacyId, Decision decision, bool estimate)
    {
        if (estimate)
        {
            return;
        }

        switch (decision.Outcome)
        {
            case Outcome.OnShare:
                if (decision.SniffedType is { } type && type != image.ContentType)
                {
                    _ = kind == CaseDocumentKind.File ? image.CorrectFileContentType(type) : image.CorrectContentType(type);
                }

                image.PlaceOnShare(legacyId, decision.Size, FileSettings.LegacyImagesProfile);
                break;
            case Outcome.Missing:
                image.MarkImportStatus(LegacyImageStatus.Missing);
                break;
            case Outcome.NeedsConversion:
                image.MarkImportStatus(LegacyImageStatus.NeedsConversion);
                break;
        }
    }

    private static void Count(Tally tally, Decision decision)
    {
        switch (decision.Outcome)
        {
            case Outcome.OnShare:
                tally.OnShare++;
                break;
            case Outcome.Missing:
                tally.Missing++;
                break;
            case Outcome.NeedsConversion:
                tally.NeedsConversion++;
                break;
        }

        tally.Empty += decision.Empty ? 1 : 0;
        tally.TooLarge += decision.TooLarge ? 1 : 0;
        tally.Unrecognized += decision.Unrecognized ? 1 : 0;
    }

    private static void Merge(Tally total, Tally part)
    {
        total.Rows += part.Rows;
        total.OnShare += part.OnShare;
        total.Missing += part.Missing;
        total.NeedsConversion += part.NeedsConversion;
        total.Empty += part.Empty;
        total.TooLarge += part.TooLarge;
        total.Unrecognized += part.Unrecognized;
        total.Corrected += part.Corrected;
        total.Unreadable += part.Unreadable;
    }

    // One listing per folder: the legacy id and size of every regular "{id}.data" file. A folder that does not exist lists as
    // empty (its rows are Missing); one that cannot be read, or is a link, lists as null (its rows stay as they were).
    // Exists is also false when the share itself is gone (a lost connection): then nothing may be called Missing, so the root is asked again.
    private static Dictionary<int, long>? List(string root, string folder)
    {
        var files = new Dictionary<int, long>();
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists)
            {
                return Directory.Exists(root) ? files : null;
            }

            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }

            foreach (var file in directory.EnumerateFiles())
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    || !file.Name.EndsWith(LegacyImageKeys.FileSuffix, StringComparison.Ordinal)
                    || !LegacyImageKeys.TryParse($"{directory.Name}/{file.Name[..^LegacyImageKeys.FileSuffix.Length]}", out var id))
                {
                    continue;
                }

                files[id] = file.Length;
            }

            return files;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadHeaderAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, useAsync: true);
            var header = new byte[CaseImage.SniffLength];
            var read = 0;
            while (read < header.Length)
            {
                var n = await file.ReadAsync(header.AsMemory(read), ct);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            return header[..read];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyDictionary<CaseDocumentKind, IReadOnlyDictionary<LegacyImageStatus, int>>> KindStatisticsAsync(AppDbContext db) =>
        (await db.CaseImages.AsNoTracking().Where(i => i.ImportStatus != null)
                .Join(db.CaseDocuments, i => i.Id, d => d.Id, (i, d) => new { d.Kind, Status = i.ImportStatus!.Value })
                .GroupBy(x => new { x.Kind, x.Status })
                .Select(g => new { g.Key.Kind, g.Key.Status, Count = g.Count() })
                .ToListAsync())
        .GroupBy(x => x.Kind)
        .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<LegacyImageStatus, int>)g.ToDictionary(x => x.Status, x => x.Count));

    private static async Task<(IReadOnlyDictionary<LegacyImageStatus, int> Totals, IReadOnlyList<LegacyImageGroupLine> Groups)> StatisticsAsync(AppDbContext db, bool byGroup)
    {
        var totals = (await db.CaseImages.AsNoTracking().Where(i => i.ImportStatus != null)
                .GroupBy(i => i.ImportStatus!.Value).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync())
            .ToDictionary(x => x.Status, x => x.Count);
        if (!byGroup)
        {
            return (totals, []);
        }

        var perGroup = await db.CaseImages.AsNoTracking().Where(i => i.ImportStatus != null)
            .Join(db.Cases, i => i.CaseId, c => c.Id, (i, c) => new { c.GroupId, Status = i.ImportStatus!.Value })
            .Join(db.Groups, x => x.GroupId, g => g.Id, (x, g) => new { g.Id, g.LegacyId, x.Status })
            .GroupBy(x => new { x.Id, x.LegacyId, x.Status })
            .Select(g => new { g.Key.Id, g.Key.LegacyId, g.Key.Status, Count = g.Count() })
            .ToListAsync();
        var lines = perGroup
            .GroupBy(x => x.LegacyId?.ToString(CultureInfo.InvariantCulture) ?? x.Id.ToString("N"))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new LegacyImageGroupLine(g.Key, g.ToDictionary(x => x.Status, x => x.Count)))
            .ToList();
        return (totals, lines);
    }
}
