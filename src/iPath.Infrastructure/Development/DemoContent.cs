using ImageMagick;
using iPath.Domain.Cases;
using iPath.Domain.Communities;

namespace iPath.Infrastructure.Development;

// The data file of seed-demo: names, texts and the image list. All synthetic. Approved real images would replace the
// ImageSpec entries (generated colour fields now) and nothing else.
public static class DemoContent
{
    public const string CommunityName = "Demo community";
    public const string CommunitySlug = "demo";
    public const string EmailDomain = "demo.example";

    public const string AdminUserName = "demo-admin";
    public const string AuthorUserName = "demo-author";
    public const string ViewerUserName = "demo-viewer";

    public const string OpenGroupName = "Demo teaching cases";
    public const string PanelGroupName = "Demo reference panel";
    public const string ClubGroupName = "Demo case club";

    public sealed record UserSpec(string UserName, string FirstName, string FamilyName);

    public enum Who { Admin, Author }

    public enum In { Open, Panel, Club }

    public sealed record ImageSpec(string Extension, string ContentType, MagickFormat Format, string Colour);

    public sealed record CaseSpec(
        In Group,
        Who Owner,
        CaseState State,
        string Title,
        string? BodySite,
        string? CaseType,
        string Description,
        ImageSpec[] Images,
        (Who Author, string Text)[] Comments);

    // The slide case is entered a little before its comments, which are posted 3 and 1 hours before the seed run (all well inside Cases:NewWindowDays).
    public const int SlideEnteredHoursAgo = 4;

    // Without slides the two fresh comments go to this case (a published case of demo-author with no comment of its own).
    public const int FreshCommentsCaseNumber = 4;

    public const string SlideDescription = "Synthetic teaching case with a whole-slide image. Open the slide and zoom in; please comment on what you see.";

    public static readonly string[] FreshCommentTexts =
    [
        "Demo comment: first look at low power, the overall architecture is preserved.",
        "Demo comment: a higher power view of the centre would help.",
    ];

    public static string EmailOf(string userName) => $"{userName}@{EmailDomain}";

    public static readonly UserSpec[] Users =
    [
        new(AdminUserName, "Demo", "Admin"),
        new(AuthorUserName, "Demo", "Author"),
        new(ViewerUserName, "Demo", "Viewer"),
    ];

    private static readonly ImageSpec Jpg = new("jpg", "image/jpeg", MagickFormat.Jpeg, "#8e3b5f");
    private static readonly ImageSpec Png = new("png", "image/png", MagickFormat.Png, "#3b5f8e");
    private static readonly ImageSpec Jpg2 = new("jpg", "image/jpeg", MagickFormat.Jpeg, "#3b8e7a");

    public static readonly CaseSpec[] Cases =
    [
        new(In.Open, Who.Admin, CaseState.Published, "Demo 1 · Skin lesion, forearm", "C44.6", "Histology",
            "Synthetic teaching case, no real patient.\nA made-up adult with a slowly growing pigmented lesion. Question to the group: benign or not, and what would you ask the clinician?",
            [Jpg, Png], [(Who.Author, "Demo comment: the edges look regular at this magnification."), (Who.Admin, "Demo comment: agreed, a deeper level would help.")]),
        new(In.Open, Who.Admin, CaseState.Published, "Demo 2 · Lymph node, neck", "C77.0", "Histology",
            "Synthetic teaching case. A made-up enlarged node; the architecture is the question.", [Jpg2], []),
        new(In.Open, Who.Author, CaseState.Published, "Demo 3 · Gastric biopsy", "C16.3", "Biopsy",
            "Synthetic teaching case. Reactive change or something to look at more closely? Please comment on the glands in image 2.",
            [Jpg, Png], [(Who.Admin, "Demo comment: foveolar hyperplasia fits a reactive change.")]),
        new(In.Open, Who.Author, CaseState.Published, "Demo 4 · Thyroid, cytology", "C73.9", "Cytology",
            "Synthetic teaching case. A made-up fine needle aspirate.", [Png], []),
        new(In.Open, Who.Author, CaseState.Draft, "Demo 5 · Draft, still being written", null, null,
            "Synthetic draft: visible to its author only.", [], []),
        new(In.Panel, Who.Admin, CaseState.Published, "Demo 6 · Soft tissue, thigh", "C49.2", "Histology",
            "Synthetic teaching case for the reference panel; only its members see it.", [Jpg], [(Who.Author, "Demo comment by a panel member.")]),
        new(In.Panel, Who.Author, CaseState.Published, "Demo 7 · Bone marrow trephine", "C42.1", "Histology",
            "Synthetic teaching case for the reference panel.", [Jpg2, Png], []),
        new(In.Club, Who.Admin, CaseState.Published, "Demo 8 · Skin, back", "C44.5", "Histology",
            "Synthetic teaching case for the case club.", [Png], [(Who.Admin, "Demo comment: welcome to the club.")]),
        new(In.Club, Who.Author, CaseState.Published, "Demo 9 · Breast core biopsy", "C50.4", "Biopsy",
            "Synthetic teaching case for the case club.", [Jpg], []),
        new(In.Club, Who.Admin, CaseState.Published, "Demo 10 · Colon polyp", "C18.9", "Biopsy",
            "Synthetic teaching case for the case club. Level of dysplasia?", [Jpg2], []),
    ];
}
