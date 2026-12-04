namespace iPath.Infrastructure.LegacyImport;

public enum LegacyPlacement
{
    // A case at the group's root: imported.
    Case,

    // A folder, an image, a file or an external slide inside an imported case (at any depth below folders): a document of that case.
    Folder,
    Image,
    File,
    ExternalSlide,

    // Listed for review, not imported (the maintainer, decision 3).
    GroupRootFolder,
    NestedCase,

    // Not imported; Reason says why.
    Skipped,
}

// Case: the legacy id of the case the object belongs to (also for a deleted or hidden object inside an imported case, so
// what the import wrote of it earlier can be removed). Parent: the legacy id of its folder, null at the case's root.
// Anchor: the review item (root folder or nested case) an object inside one belongs to. SortOrder: the rank among its
// siblings by (sort_nr, legacy id), so iPath keeps the legacy order.
public sealed record LegacyTreeNode(LegacyObjectRow Row, LegacyPlacement Placement, int? Case, int? Parent, int? Anchor, string? Reason, int SortOrder);

public static class LegacySkipReason
{
    public const string Deleted = "Deleted";
    public const string InsideDeleted = "InsideDeleted";
    public const string Hidden = "Hidden";
    public const string InsideHidden = "InsideHidden";
    public const string Orphan = "Orphan";
    public const string InsideOrphan = "InsideOrphan";
    public const string InsideGroupRootFolder = "InsideGroupRootFolder";
    public const string InsideNestedCase = "InsideNestedCase";
    public const string InsideSkipped = "InsideSkipped";
    public const string Cycle = "Cycle";

    // Other classes: "Class:textslide", "Class:video", …; at the group's root "RootClass:news", ….
    public static string Class(string legacyClass) => $"Class:{legacyClass}";

    public static string RootClass(string legacyClass) => $"RootClass:{legacyClass}";
}

// Where every object of a group's tree goes (the maintainer's decisions 2 and 3): cases at the root are imported with their folders
// and images, flattened only where the tree holds what iPath does not model; folders at the root and cases inside cases
// are listed for review with what they hold; deleted objects and everything below them are left out.
public static class LegacyTree
{
    public const string CaseClass = "case";
    public const string FolderClass = "folder";
    public const string ImageClass = "image";
    public const string FileClass = "file";
    public const string DotslideClass = "dotslide";

    public static Dictionary<int, LegacyTreeNode> Classify(IReadOnlyList<LegacyObjectRow> rows)
    {
        var byId = rows.ToDictionary(r => r.Id);
        var ranks = rows
            .GroupBy(r => IsRoot(r) ? 0 : r.ParentId!.Value)
            .SelectMany(g => g.OrderBy(r => r.SortNr).ThenBy(r => r.Id).Select((r, i) => (r.Id, Rank: i)))
            .ToDictionary(x => x.Id, x => x.Rank);
        var nodes = new Dictionary<int, LegacyTreeNode>();
        var visiting = new HashSet<int>();

        LegacyTreeNode Resolve(LegacyObjectRow row)
        {
            if (nodes.TryGetValue(row.Id, out var known))
            {
                return known;
            }

            if (!visiting.Add(row.Id))
            {
                return Node(row, LegacyPlacement.Skipped, reason: LegacySkipReason.Cycle);
            }

            var node = Place(row);
            visiting.Remove(row.Id);
            nodes[row.Id] = node;
            return node;
        }

        LegacyTreeNode Node(LegacyObjectRow row, LegacyPlacement placement, int? @case = null, int? parent = null, int? anchor = null, string? reason = null) =>
            new(row, placement, @case, parent, anchor, reason, ranks[row.Id]);

        LegacyTreeNode Place(LegacyObjectRow row)
        {
            if (IsRoot(row) && LegacyContentMapping.IsDeleted(row.Status))
            {
                return Node(row, LegacyPlacement.Skipped, reason: LegacySkipReason.Deleted);
            }

            if (IsRoot(row))
            {
                return row.Class switch
                {
                    CaseClass => Node(row, LegacyPlacement.Case, @case: row.Id),
                    FolderClass => Node(row, LegacyPlacement.GroupRootFolder, anchor: row.Id),
                    _ => Node(row, LegacyPlacement.Skipped, reason: LegacySkipReason.RootClass(row.Class)),
                };
            }

            if (!byId.TryGetValue(row.ParentId!.Value, out var parentRow))
            {
                return Node(row, LegacyPlacement.Skipped, reason: LegacyContentMapping.IsDeleted(row.Status) ? LegacySkipReason.Deleted : LegacySkipReason.Orphan);
            }

            var parent = Resolve(parentRow);
            if (LegacyContentMapping.IsDeleted(row.Status))
            {
                return Node(row, LegacyPlacement.Skipped, @case: ContentCase(parent), anchor: parent.Anchor, reason: LegacySkipReason.Deleted);
            }

            return parent.Placement switch
            {
                LegacyPlacement.Skipped => Node(row, LegacyPlacement.Skipped, @case: ContentCase(parent), anchor: parent.Anchor, reason: Inside(parent.Reason!)),
                LegacyPlacement.GroupRootFolder or LegacyPlacement.NestedCase =>
                    Node(row, LegacyPlacement.Skipped, anchor: parent.Anchor, reason: InsideReview(parent.Placement)),
                LegacyPlacement.Case or LegacyPlacement.Folder when LegacyContentMapping.SkipsHiddenChild(row.Status) =>
                    Node(row, LegacyPlacement.Skipped, @case: parent.Case, reason: LegacySkipReason.Hidden),
                LegacyPlacement.Case or LegacyPlacement.Folder => row.Class switch
                {
                    CaseClass => Node(row, LegacyPlacement.NestedCase, @case: parent.Case, anchor: row.Id),
                    FolderClass => Node(row, LegacyPlacement.Folder, @case: parent.Case, parent: Folder(parent)),
                    ImageClass => Node(row, LegacyPlacement.Image, @case: parent.Case, parent: Folder(parent)),
                    FileClass => Node(row, LegacyPlacement.File, @case: parent.Case, parent: Folder(parent)),
                    DotslideClass => Node(row, LegacyPlacement.ExternalSlide, @case: parent.Case, parent: Folder(parent)),
                    _ => Node(row, LegacyPlacement.Skipped, @case: parent.Case, reason: LegacySkipReason.Class(row.Class)),
                },
                _ => Node(row, LegacyPlacement.Skipped, @case: parent.Case, reason: LegacySkipReason.Class(row.Class)),
            };
        }

        foreach (var row in rows)
        {
            Resolve(row);
        }

        return nodes;
    }

    // Deleted or hidden in legacy, inside an imported case: what an earlier run wrote of it goes (P1b fix round, decision 2).
    public static bool IsGoneFromCase(LegacyTreeNode node) =>
        node is { Placement: LegacyPlacement.Skipped, Case: not null }
        && node.Reason is LegacySkipReason.Deleted or LegacySkipReason.InsideDeleted or LegacySkipReason.Hidden or LegacySkipReason.InsideHidden;

    // Another class inside an imported case (file, video, form, …): not imported, but a comment on it moves to the case.
    public static bool IsUnsupportedClass(LegacyTreeNode node) =>
        node is { Placement: LegacyPlacement.Skipped, Case: not null } && node.Reason?.StartsWith("Class:", StringComparison.Ordinal) == true;

    // Cases and images inside each review item (all levels), deleted ones left out.
    public static Dictionary<int, (int Cases, int Images)> ReviewCounts(IEnumerable<LegacyTreeNode> nodes)
    {
        var counts = new Dictionary<int, (int Cases, int Images)>();
        foreach (var node in nodes.Where(n => n.Anchor is not null && n.Reason is not (LegacySkipReason.Deleted or LegacySkipReason.InsideDeleted)))
        {
            if (node.Anchor == node.Row.Id)
            {
                continue;
            }

            var (cases, images) = counts.GetValueOrDefault(node.Anchor!.Value);
            counts[node.Anchor.Value] = node.Row.Class switch
            {
                CaseClass => (cases + 1, images),
                ImageClass => (cases, images + 1),
                _ => (cases, images),
            };
        }

        return counts;
    }

    // The imported case an object belongs to, also below a deleted or hidden object of that case.
    private static int? ContentCase(LegacyTreeNode parent) =>
        parent.Placement is LegacyPlacement.Case or LegacyPlacement.Folder || IsGoneFromCase(parent) ? parent.Case : null;

    private static int? Folder(LegacyTreeNode parent) => parent.Placement == LegacyPlacement.Folder ? parent.Row.Id : null;

    // The cases migrated from iPath 0.4/0.7 carry parent_id -1 (ipath04_to_ipath2.php) for "no parent".
    private static bool IsRoot(LegacyObjectRow row) => row.ParentId is null or <= 0 || row.ParentId == row.Id;

    private static string Inside(string reason) => reason switch
    {
        LegacySkipReason.Deleted or LegacySkipReason.InsideDeleted => LegacySkipReason.InsideDeleted,
        LegacySkipReason.Hidden or LegacySkipReason.InsideHidden => LegacySkipReason.InsideHidden,
        LegacySkipReason.Orphan or LegacySkipReason.InsideOrphan => LegacySkipReason.InsideOrphan,
        LegacySkipReason.InsideGroupRootFolder or LegacySkipReason.InsideNestedCase => reason,
        _ => LegacySkipReason.InsideSkipped,
    };

    private static string InsideReview(LegacyPlacement placement) =>
        placement == LegacyPlacement.GroupRootFolder ? LegacySkipReason.InsideGroupRootFolder : LegacySkipReason.InsideNestedCase;
}
