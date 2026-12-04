using System.Text.RegularExpressions;

namespace iPath.Api.Tests.Conventions;

// CGRACE1: a comment is a draft during its grace time and only its author sees it. Every read of the comments table goes through ContentAccess.NotDrafts (directly,
// or through VisibleComments, which applies it). This test lists the places in src that touch the table and fails for a new one: whoever adds a reader has to
// decide whether it needs the filter and add it here with the reason. Writers, the import and the admin's draft-trash purge are listed too (they are not "reading the
// case"; the admin's data tools are untouched).
public sealed partial class CommentReadPathTests
{
    // file (under src) -> how many lines touch the table, and why they are fine.
    private static readonly Dictionary<string, int> Allowed = new()
    {
        ["iPath.Application/Groups/ContentAccess.cs"] = 4,        // the filter itself (NotDrafts, VisibleComments) and the blind-opinion checks
        ["iPath.Application/Cases/Comments.cs"] = 6,              // the handlers: lookup behind VisibleComments, the author's own idempotent post, add, the job, the reveal
        ["iPath.Application/Cases/Sync.cs"] = 3,                  // which cases to send again (the content goes through GetCase, i.e. VisibleComments)
        ["iPath.Application/Cases/CaseEntry.cs"] = 1,             // "has comments" for the blind switch: NotDrafts
        ["iPath.Application/Rooms/RoomHandlers.cs"] = 1,          // the room's guests: NotDrafts
        ["iPath.Application/Admin/DraftTrash.cs"] = 2,            // the admin's purge of a trashed draft case (data tool)
        ["iPath.Infrastructure/Files/Drive/CaseJson.cs"] = 1,     // the backup: NotDrafts
        ["iPath.Infrastructure/LegacyImport/LegacyReviewPlaybook.cs"] = 2,   // the import's own reports
        ["iPath.Infrastructure/LegacyImport/LegacyGroupImport.cs"] = 3,      // the import writes and re-reads its comments
        ["iPath.Infrastructure/Persistence/AppDbContext.cs"] = 1,            // the DbSet
        ["iPath.Similarity/Source/CaseSource.cs"] = 1,            // the similarity index reads published final assessments only (NotifiedOn IS NOT NULL)
    };

    // Files that must apply the filter (by name) because they serve readers.
    private static readonly string[] MustFilter =
    [
        "iPath.Application/Cases/Comments.cs", "iPath.Application/Cases/CaseQueries.cs", "iPath.Application/Cases/CaseList.cs", "iPath.Application/Cases/Sync.cs",
        "iPath.Application/Cases/CaseEntry.cs", "iPath.Application/Rooms/RoomHandlers.cs", "iPath.Infrastructure/Files/Drive/CaseJson.cs", "iPath.Infrastructure/Notifications/LiveEventDispatcher.cs",
    ];

    [Fact(Timeout = TestTimeouts.Flow)]
    public void EveryReaderOfTheCommentsTable_IsListed()
    {
        var src = Path.Combine(RepositoryPaths.Root, "src");
        var found = new Dictionary<string, int>();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(src, file).Replace('\\', '/');
            if (relative.Contains("/Migrations/") || relative.Contains("/Generated/") || relative.Contains("/bin/") || relative.Contains("/obj/") || relative.Contains("/Development/")
                || relative.Contains("Migrations."))
            {
                continue;
            }

            var count = File.ReadLines(file).Count(line => TableAccess().IsMatch(line));
            if (count > 0)
            {
                found[relative] = count;
            }
        }

        found.Should().BeEquivalentTo(Allowed, "a new place that touches the comments table must go through ContentAccess.NotDrafts (or VisibleComments) and be listed here with its reason");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TheReaders_UseTheFilter()
    {
        var src = Path.Combine(RepositoryPaths.Root, "src");
        foreach (var relative in MustFilter)
        {
            var text = File.ReadAllText(Path.Combine(src, relative));
            (text.Contains("NotDrafts") || text.Contains("VisibleComments")).Should().BeTrue($"{relative} reads comments for a reader");
        }

        File.ReadAllText(Path.Combine(src, "iPath.Similarity/Source/CaseSource.cs")).Should().Contain("NotifiedOn", "the similarity index must not read a draft");
    }

    [GeneratedRegex(@"\b[dD]b\.Comments\b|Set<Comment>\(\)|T\(""Comments""\)|\bComments\.(Add|Where|Any|Count)")]
    private static partial Regex TableAccess();
}
