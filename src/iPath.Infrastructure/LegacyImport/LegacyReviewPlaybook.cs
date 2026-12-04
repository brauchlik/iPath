using System.Globalization;
using System.Text;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.LegacyImport;

public sealed record PlaybookExample(int LegacyId, Guid CaseId, string Kind);

public static class PlaybookReasons
{
    public const string FolderRefused = "FolderRefused";
}

// PLAY1: after a writing content run, a Markdown file for the reviewer: per import feature a few example cases (a link to the
// case page, the legacy id, a fixed check sentence). The file holds real case ids and links and never a title, a caption, a
// comment text, a name or a file name. It lies next to the Files root (its parent folder), never inside the repository, the
// Files root or the web root; it is created new for every run and the path is never logged or reported (the file name only).
public sealed class LegacyReviewPlaybook(
    IServiceScopeFactory scopes,
    AccountSettings account,
    FileSettings files,
    IHostEnvironment environment,
    TimeProvider time,
    ILogger<LegacyReviewPlaybook> logger)
{
    public const int DefaultExamples = 3;
    public const int MaxExamples = 10;

    private const int ChunkSize = 500;

    public static string FileNameOf(Guid runId) => $"review-playbook-{runId:D}.md";

    // The file name written, or null when it was not (counted by the caller; the log names the reason, never the folder).
    public async Task<string?> WriteAsync(
        Guid runId,
        IReadOnlyCollection<LegacyRunRow> rows,
        IReadOnlyList<LegacyContentGroupResult> groups,
        int examples,
        string? folderOverride,
        CancellationToken ct)
    {
        string? created = null;
        var folder = folderOverride ?? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(files.Root));
        try
        {
            if (string.IsNullOrEmpty(folder) || IsRefused(folder))
            {
                logger.LogWarning("Legacy content import {RunId}: the review playbook was not written ({Reason})", runId, PlaybookReasons.FolderRefused);
                return null;
            }

            var text = await BuildAsync(runId, rows, groups, Math.Clamp(examples, 1, MaxExamples), ct);
            Directory.CreateDirectory(folder);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            var name = FileNameOf(runId);
            var path = Path.Combine(folder, name);
            await using (var stream = new FileStream(path, options))
            {
                created = path;
                await stream.WriteAsync(new UTF8Encoding(false).GetBytes(text), ct);
            }

            logger.LogInformation("Legacy content import {RunId}: review playbook {FileName} written", runId, name);
            return name;
        }
        catch (Exception ex)
        {
            DeleteQuietly(created);
            // The exception's message names the path: only its type goes to the log.
            logger.LogWarning("Legacy content import {RunId}: the review playbook was not written ({Reason})", runId, ex.GetType().Name);
            return null;
        }
    }

    // A half-written file would hold real links: it goes.
    private static void DeleteQuietly(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private bool IsRefused(string folder)
    {
        var roots = new[] { files.Root, files.Cache.Folder }
            .Concat(files.Profiles.Values.Select(p => p.Root))
            .Concat(files.LegacyImagesFolder is { } share ? [share] : []);
        var webRoots = new[] { Path.Combine(environment.ContentRootPath, "wwwroot"), Path.Combine(AppContext.BaseDirectory, "wwwroot") };
        return WorkingTree.Contains(Path.Combine(folder, "x"))
            || roots.Concat(webRoots).Any(root => FileSettings.IsSameOrInside(folder, root));
    }

    // The examples of one feature: the first N by legacy id, so the same rows always give the same examples.
    public static IReadOnlyList<PlaybookExample> Pick(IEnumerable<PlaybookExample> candidates, int count) =>
        candidates.OrderBy(e => e.LegacyId).ThenBy(e => e.CaseId).Take(count).ToList();

    private async Task<string> BuildAsync(Guid runId, IReadOnlyCollection<LegacyRunRow> rows, IReadOnlyList<LegacyContentGroupResult> groups, int examples, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var known = await ResolveAsync(db, rows, ct);
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.AppendLine(inv, $"# Review playbook of content import run {runId}");
        text.AppendLine();
        text.AppendLine(inv, $"Created {time.GetUtcNow():u}. Legacy groups in this run: {string.Join(", ", groups.Where(g => g.Ran).Select(g => g.LegacyGroupId).Order())}.");
        text.AppendLine();
        text.AppendLine("This file holds real case ids and links: keep it out of the repository, logs and reports. It holds no titles, captions, comment texts, names or file names, only links, legacy ids and fixed check sentences.");
        text.AppendLine();
        text.AppendLine(inv, $"Per feature at most {examples} examples: the first rows by legacy id that this run imported or updated.");

        foreach (var feature in Features(rows, known))
        {
            Section(text, feature.Title, feature.Check, Pick(feature.Candidates, examples));
        }

        await BigAndSmallAsync(text, db, known, ct);
        SkippedSection(text, groups);
        if (known.NotCheckedImages > 0)
        {
            text.AppendLine();
            text.AppendLine(inv, $"{known.NotCheckedImages} image(s) written in this run are not checked against the legacy image share yet; run check-legacy-images, then the share and placeholder examples can be listed.");
        }

        return text.ToString();
    }

    private IEnumerable<(string Title, string Check, IEnumerable<PlaybookExample> Candidates)> Features(IReadOnlyCollection<LegacyRunRow> rows, Known known)
    {
        var written = rows.Where(r => r.Outcome is LegacyRowOutcome.Imported or LegacyRowOutcome.Updated).ToList();
        IEnumerable<PlaybookExample> Of(string kind, Func<LegacyRunRow, bool>? where = null) =>
            written.Where(r => r.Kind == kind && (where?.Invoke(r) ?? true)).Select(known.Example).OfType<PlaybookExample>();

        IEnumerable<PlaybookExample> Docs(string kind, Func<DocRow, bool> where) =>
            written.Where(r => r.Kind == kind && known.Documents.TryGetValue(r.LegacyId, out var d) && where(d)).Select(known.Example).OfType<PlaybookExample>();

        IEnumerable<PlaybookExample> Images(Func<LegacyImageStatus?, bool> where) =>
            written.Where(r => r.Kind == "Image" && known.Documents.TryGetValue(r.LegacyId, out var d) && where(known.Status.GetValueOrDefault(d.Id))).Select(known.Example).OfType<PlaybookExample>();

        yield return ("Short caption as title", "Open the case: the image shows its caption as the title.", Docs("Image", d => d.HasTitle));
        yield return ("Long caption as description", "Open the case: a long or multi-line caption sits in the image description, not in the title.", Docs("Image", d => d.HasDescription));
        yield return ("Image comment", "Open the case: the image's own legacy comment appears as a comment linked to that image.", Of("ImageComment"));
        yield return ("Magnification", "Open the case: the image shows its magnification, for example 40x.", Docs("Image", d => d.HasMagnification));
        yield return ("Image on the share", "Open the case: the image shows from the legacy share (status OnShare).", Images(s => s == LegacyImageStatus.OnShare));
        yield return ("Image placeholder", "Open the case: the image shows the placeholder (status Missing or NeedsConversion).", Images(s => s is LegacyImageStatus.Missing or LegacyImageStatus.NeedsConversion));
        yield return ("File document", "Open the case: the file shows as a tile with its description and downloads.", Of("File"));
        yield return ("Folder", "Open the case: the folder shows at the case's top level with its contents.", Docs("Folder", d => d.ParentId is null));
        yield return ("Nested folder", "Open the case: the folder sits inside another folder, with its contents.", Docs("Folder", d => d.ParentId is not null));
        yield return ("External slide", "Open the case: the external slide shows and opens on its own server.", Of("ExternalSlide"));
        yield return ("Blind opinions", "Open the case: comments of others are hidden until you have written your own (blind opinions).", written.Where(r => r.Kind == "Case" && known.Blind.Contains(r.LegacyId)).Select(known.Example).OfType<PlaybookExample>());
        yield return ("Restored", "Open the case: the item removed here is back, as the old iPath still has it.", rows.Where(r => r.Outcome == LegacyRowOutcome.Restored).Select(known.Example).OfType<PlaybookExample>());
        yield return ("Overwritten (ChangedHere)", "Open the case: the item shows the old iPath's content again; the edit made here is gone.", rows.Where(r => r.Reason == LegacyImportReasons.ChangedHere).Select(known.Example).OfType<PlaybookExample>());
    }

    private void Section(StringBuilder text, string title, string check, IReadOnlyList<PlaybookExample> picked)
    {
        text.AppendLine().AppendLine($"## {title}").AppendLine();
        if (picked.Count == 0)
        {
            text.AppendLine("No examples in this run.");
            return;
        }

        foreach (var example in picked)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {Link(example.CaseId)} | legacy id {example.LegacyId} ({example.Kind}) | {check}");
        }
    }

    private string Link(Guid caseId) => new Uri(account.PublicBaseUrl, $"cases/{caseId}").ToString();

    // The case with the most documents and comments and the one with the fewest, among the lowest-numbered cases this run wrote
    // to (at most LegacyRunRows.MinimumLimit, so the counting is one bounded query however big the run was).
    private async Task BigAndSmallAsync(StringBuilder text, AppDbContext db, Known known, CancellationToken ct)
    {
        text.AppendLine().AppendLine("## Big and small case").AppendLine();
        var legacyIds = new Dictionary<Guid, int>();
        foreach (var chunk in known.CaseOf.Values.Distinct().Chunk(ChunkSize))
        {
            var ids = chunk.ToList();
            foreach (var row in await db.Cases.AsNoTracking().Where(c => ids.Contains(c.Id) && c.LegacyId != null).Select(c => new { c.Id, LegacyId = c.LegacyId!.Value }).ToListAsync(ct))
            {
                legacyIds[row.Id] = row.LegacyId;
            }
        }

        var caseIds = legacyIds.OrderBy(c => c.Value).Take(LegacyRunRows.MinimumLimit).Select(c => c.Key).ToList();
        var weights = new Dictionary<Guid, int>();
        foreach (var row in await db.CaseDocuments.AsNoTracking().Where(d => caseIds.Contains(d.CaseId)).GroupBy(d => d.CaseId).Select(g => new { Id = g.Key, N = g.Count() }).ToListAsync(ct))
        {
            weights[row.Id] = weights.GetValueOrDefault(row.Id) + row.N;
        }

        foreach (var row in await db.Comments.AsNoTracking().Where(c => caseIds.Contains(c.CaseId)).GroupBy(c => c.CaseId).Select(g => new { Id = g.Key, N = g.Count() }).ToListAsync(ct))
        {
            weights[row.Id] = weights.GetValueOrDefault(row.Id) + row.N;
        }

        var candidates = caseIds.Where(legacyIds.ContainsKey).Select(id => (Id: id, Legacy: legacyIds[id], Weight: weights.GetValueOrDefault(id))).ToList();
        if (candidates.Count < 2 || candidates.Max(c => c.Weight) == candidates.Min(c => c.Weight))
        {
            text.AppendLine("No examples in this run.");
            return;
        }

        var big = candidates.OrderByDescending(c => c.Weight).ThenBy(c => c.Legacy).First();
        var small = candidates.OrderBy(c => c.Weight).ThenBy(c => c.Legacy).First();
        text.AppendLine(CultureInfo.InvariantCulture, $"- {Link(big.Id)} | legacy id {big.Legacy} (Case, big: {big.Weight} documents and comments) | Open the case: every document and comment of the old case is there, in order.");
        text.AppendLine(CultureInfo.InvariantCulture, $"- {Link(small.Id)} | legacy id {small.Legacy} (Case, small: {small.Weight} documents and comments) | Open the case: the few documents and comments of the old case are all there.");
    }

    private static void SkippedSection(StringBuilder text, IReadOnlyList<LegacyContentGroupResult> groups)
    {
        text.AppendLine().AppendLine("## Skipped items (counts only, no examples)").AppendLine();
        var skipped = groups.SelectMany(g => g.Counts)
            .Where(c => c.Outcome == LegacyRowOutcome.Skipped && LegacyContentGroupResult.Kinds.Contains(c.Kind))
            .GroupBy(c => $"{c.Kind}.{c.Reason}")
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        if (skipped.Count == 0)
        {
            text.AppendLine("No examples in this run.");
            return;
        }

        foreach (var group in skipped)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {group.Key}: {group.Sum(c => c.Count)}");
        }
    }

    private sealed record DocRow(int LegacyId, Guid Id, Guid CaseId, Guid? ParentId, bool HasTitle, bool HasDescription, bool HasMagnification);

    private sealed class Known
    {
        public HashSet<int> Blind { get; } = [];

        public Dictionary<int, DocRow> Documents { get; } = [];

        public Dictionary<Guid, LegacyImageStatus?> Status { get; } = [];

        public Dictionary<int, Guid> Comments { get; } = [];

        public Dictionary<(string Kind, int LegacyId), Guid> CaseOf { get; } = [];

        public int NotCheckedImages { get; set; }

        public PlaybookExample? Example(LegacyRunRow row) =>
            CaseOf.TryGetValue((row.Kind, row.LegacyId), out var caseId) ? new PlaybookExample(row.LegacyId, caseId, row.Kind) : null;
    }

    // One read-only query per kind over the run's ids; an id a rolled-back batch noted is simply not found.
    private static async Task<Known> ResolveAsync(AppDbContext db, IReadOnlyCollection<LegacyRunRow> rows, CancellationToken ct)
    {
        var known = new Known();
        var documentKinds = new[] { "Image", "File", "Folder", "ExternalSlide" };
        foreach (var chunk in rows.Where(r => r.Kind == "Case").Select(r => r.LegacyId).Chunk(ChunkSize))
        {
            var ids = chunk.Select(i => (int?)i).ToList();
            foreach (var row in await db.Cases.AsNoTracking().Where(c => ids.Contains(c.LegacyId)).Select(c => new { LegacyId = c.LegacyId!.Value, c.Id, c.CommentsHiddenUntilOwnComment }).ToListAsync(ct))
            {
                known.CaseOf[("Case", row.LegacyId)] = row.Id;
                if (row.CommentsHiddenUntilOwnComment)
                {
                    known.Blind.Add(row.LegacyId);
                }
            }
        }

        foreach (var chunk in rows.Where(r => documentKinds.Contains(r.Kind)).Select(r => r.LegacyId).Distinct().Chunk(ChunkSize))
        {
            var ids = chunk.Select(i => (int?)i).ToList();
            var documents = await db.CaseDocuments.AsNoTracking()
                .Where(d => ids.Contains(d.LegacyId))
                .Select(d => new DocRow(d.LegacyId!.Value, d.Id, d.CaseId, d.ParentId, d.Metadata.Title != null, d.Metadata.Description != null, d.Metadata.Magnification != null))
                .ToListAsync(ct);
            foreach (var document in documents)
            {
                known.Documents[document.LegacyId] = document;
            }
        }

        foreach (var row in rows.Where(r => documentKinds.Contains(r.Kind) && known.Documents.ContainsKey(r.LegacyId)))
        {
            known.CaseOf[(row.Kind, row.LegacyId)] = known.Documents[row.LegacyId].CaseId;
        }

        var imageDocuments = rows.Where(r => r.Kind == "Image" && known.Documents.ContainsKey(r.LegacyId)).Select(r => known.Documents[r.LegacyId].Id).Distinct().ToList();
        foreach (var chunk in imageDocuments.Chunk(ChunkSize))
        {
            var ids = chunk.ToList();
            foreach (var image in await db.CaseImages.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.ImportStatus }).ToListAsync(ct))
            {
                known.Status[image.Id] = image.ImportStatus;
            }
        }

        known.NotCheckedImages = known.Status.Values.Count(s => s == LegacyImageStatus.NotChecked);

        // Comments are keyed on their own legacy id; an image's comment on the image's, made negative.
        var commentKeys = rows.Where(r => r.Kind is "Comment" or "ImageComment").Select(r => (Row: r, Key: r.Kind == "ImageComment" ? -r.LegacyId : r.LegacyId)).ToList();
        foreach (var chunk in commentKeys.Select(c => c.Key).Distinct().Chunk(ChunkSize))
        {
            var ids = chunk.Select(i => (int?)i).ToList();
            foreach (var row in await db.Comments.AsNoTracking().Where(c => ids.Contains(c.LegacyId)).Select(c => new { LegacyId = c.LegacyId!.Value, c.CaseId }).ToListAsync(ct))
            {
                known.Comments[row.LegacyId] = row.CaseId;
            }
        }

        foreach (var (row, key) in commentKeys.Where(c => known.Comments.ContainsKey(c.Key)))
        {
            known.CaseOf[(row.Kind, row.LegacyId)] = known.Comments[key];
        }

        return known;
    }
}
