using ImageMagick;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Files;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Development;

// seed-dev's synthetic content, after DevelopmentSeed: in the default community an Inherit group and an Own group, a
// second account (a member of the Own group only, so the two modes differ), 13 cases in all four publication states (one with blind opinions)
// with generated images (one case also holds a folder with an image and a subfolder with another), and a few comments. All names and texts are made up. Same rules as DevelopmentSeed: checked
// first, through the domain, in one save (the user store does not save on its own); a second run finds the groups and changes
// nothing. The images are written to the blob store before the save (expensive work stays out of it) and registered as pending, so a
// failed save deletes them again (H1 X14, as DemoSeed does).
public sealed class DevelopmentContentSeed(
    AppDbContext db,
    UserManager<User> users,
    IBlobStorage blobs,
    IPendingBlobs pendingBlobs,
    IOperationClock clock,
    ILogger<DevelopmentContentSeed> logger)
{
    public const string InheritGroupName = "Sample consultations";
    public const string OwnGroupName = "Sample reference panel";
    public const string MemberUserName = "dev-member";
    public const string MemberFirstName = "Sample";
    public const string MemberFamilyName = "Member";
    public const int CaseCount = 13;
    public const string BlindCaseTitle = "Sample 13 · Blind opinions (consensus)";
    public const string FolderTitle = "Sample folder · Levels";
    public const string SubfolderTitle = "Sample subfolder · Special stains";

    private enum Owner
    {
        Admin,
        Member,
    }

    private sealed record ImageSpec(string Extension, string ContentType, MagickFormat Format);

    private sealed record CaseSpec(
        bool InOwnGroup,
        Owner Owner,
        CaseState State,
        string Title,
        string? BodySite,
        string? CaseType,
        DescriptionFormat Format,
        string? Description,
        ImageSpec[] Images,
        (Owner Author, string Text)[] Comments,
        bool WithFolder = false,
        bool LongDiscussion = false,
        bool Blind = false);

    private static readonly ImageSpec Jpg = new("jpg", "image/jpeg", MagickFormat.Jpeg);
    private static readonly ImageSpec Png = new("png", "image/png", MagickFormat.Png);
    private static readonly ImageSpec Tif = new("tif", "image/tiff", MagickFormat.Tiff);
    private static readonly ImageSpec Bmp = new("bmp", "image/bmp", MagickFormat.Bmp);

    private static readonly CaseSpec[] Cases =
    [
        new(false, Owner.Admin, CaseState.Published, "Sample 1 · Skin excision, forearm", "C44.6", "Histology", DescriptionFormat.Plain,
            "Synthetic sample case.\nQuestion: benign or not?", [Jpg, Png],
            [(Owner.Admin, "Sample comment: please add a higher magnification."), (Owner.Admin, "Sample comment: added as image 2.")]),
        new(false, Owner.Admin, CaseState.Published, "Sample 2 · Lymph node, neck", "C77.0", "Histology", DescriptionFormat.LegacyHtml,
            "<p><b>Synthetic</b> sample with a description in the old iPath's HTML.</p><ul><li>Point one</li><li>Point two</li></ul>", [Tif],
            [(Owner.Admin, "Sample comment on a legacy-style case.")]),
        new(false, Owner.Admin, CaseState.Published, "Sample 3 · Gastric biopsy", "C16.3", "Biopsy", DescriptionFormat.Plain,
            LongDescription, [Jpg, Jpg, Bmp], [], WithFolder: true, LongDiscussion: true),
        new(false, Owner.Admin, CaseState.Published, "Sample 4 · Thyroid, no images yet", "C73.9", "Cytology", DescriptionFormat.Plain,
            null, [], []),
        new(false, Owner.Admin, CaseState.Unpublished, "Sample 5 · Unpublished case", "C50.4", "Biopsy", DescriptionFormat.Plain,
            "Synthetic sample: visible to the owner, moderators and community admins only.", [Jpg], []),
        new(false, Owner.Admin, CaseState.Draft, "Sample 6 · Draft case", null, null, DescriptionFormat.Plain,
            "Synthetic sample draft.", [Png], []),
        new(false, Owner.Admin, CaseState.Removed, "Sample 7 · Removed case", "C22.0", "Biopsy", DescriptionFormat.Plain,
            "Synthetic sample: visible to moderators and community admins only.", [Jpg], []),
        new(true, Owner.Member, CaseState.Published, "Sample 8 · Soft tissue, thigh", "C49.2", "Histology", DescriptionFormat.Plain,
            "Synthetic sample in the Own group.", [Jpg, Png],
            [(Owner.Member, "Sample comment by the member."), (Owner.Admin, "Sample answer by the admin.")]),
        new(true, Owner.Member, CaseState.Published, "Sample 9 · Bone marrow trephine", "C42.1", "Histology", DescriptionFormat.Plain,
            null, [Jpg], []),
        new(true, Owner.Member, CaseState.Unpublished, "Sample 10 · Unpublished in the Own group", "C53.9", null, DescriptionFormat.Plain,
            "Synthetic sample.", [Png], []),
        new(true, Owner.Member, CaseState.Draft, "Sample 11 · Draft in the Own group", null, null, DescriptionFormat.Plain,
            null, [], []),
        new(true, Owner.Admin, CaseState.Published, "Sample 12 · Skin, back", "C44.5", "Histology", DescriptionFormat.Plain,
            "Synthetic sample by the admin in the Own group.", [Jpg], [(Owner.Member, "Sample comment.")]),

        // D1: a case with blind opinions (consensus), so the rule can be tried; nobody has given an opinion yet.
        new(false, Owner.Admin, CaseState.Published, BlindCaseTitle, "C44.3", "Histology", DescriptionFormat.Plain,
            "Synthetic sample: each member gives an opinion first; the others' opinions show once one's own is locked.", [Png], [],
            Blind: true),
    ];

    // UI P2: one long case for the case page's screenshots (a long paper, a long discussion).
    private const string LongDescription =
        "Synthetic sample case with three images and a folder.\n\n"
        + "Clinical history: a made-up patient in their fifties with upper abdominal discomfort for several months. Endoscopy "
        + "showed a slightly raised, reddened area in the antrum; three biopsies were taken. No previous gastric disease is "
        + "known in this sample, and no medication is listed. See https://example.org/sample-guideline for the sample protocol.\n\n"
        + "Macroscopy: three grey-white fragments, 2 to 4 mm each, embedded in one block. Levels and two special stains "
        + "are in the folder.\n\n"
        + "Question to the panel: is this reactive gastropathy, or is there anything that needs a closer look? Please comment "
        + "on the glandular architecture in image 2 and on the inflammatory infiltrate.";

    private static readonly string[] DiscussionLines =
    [
        "Sample comment: the architecture looks preserved at low power.",
        "Sample comment: I would like to see the special stains first.",
        "Sample comment: the infiltrate is mostly lymphocytes and plasma cells.",
        "Sample comment: agree, no convincing atypia in this field.",
        "Sample comment: the foveolar hyperplasia fits a reactive change.",
        "Sample comment: a second level would help with the area at the lower edge.",
        "Sample comment: added the levels to the folder.",
        "Sample comment: thanks, the lower edge is clearer now.",
        "Sample comment: no organisms seen on the special stain.",
        "Sample comment: I would sign this out as reactive gastropathy.",
        "Sample comment: same opinion; suggest follow-up only if symptoms persist.",
        "Sample comment: thank you all, closing the question.",
    ];

    private static readonly MagickColor[] Colours =
    [
        new("#8e3b5f"), new("#b5527a"), new("#5f3b8e"), new("#3b5f8e"), new("#3b8e7a"), new("#8e6a3b"),
    ];

    // Runs only when the base seed succeeded, and adds its lines to that report.
    public async Task<DevelopmentSeedReport> RunAsync(DevelopmentSeedRequest request, DevelopmentSeedReport seeded, CancellationToken ct)
    {
        if (!seeded.Succeeded)
        {
            return seeded;
        }

        var created = new List<string>(seeded.Created);
        var skipped = new List<string>(seeded.Skipped);
        var now = clock.UtcNow;

        // Everything is checked before anything is changed.
        var communityId = (await db.SystemSettings.SingleOrDefaultAsync(ct))?.DefaultCommunityId;
        var community = communityId is null ? null : await db.Communities.SingleOrDefaultAsync(c => c.Id == communityId, ct);
        var admin = request.Email is null ? null : await users.FindByEmailAsync(request.Email);
        if (community is null || admin is null)
        {
            return DevelopmentSeedReport.Failed("Sample content needs the default community and the development admin; nothing changed.");
        }

        var groupNames = new[] { Group.Normalize(InheritGroupName), Group.Normalize(OwnGroupName) };
        var existing = await db.Groups.CountAsync(g => g.CommunityId == community.Id && groupNames.Contains(g.NormalizedName), ct);
        if (existing == groupNames.Length)
        {
            skipped.Add($"Sample groups \"{InheritGroupName}\" and \"{OwnGroupName}\" exist; sample content left alone.");
            return new DevelopmentSeedReport(created, skipped);
        }

        if (existing > 0)
        {
            return DevelopmentSeedReport.Failed($"Only one of the sample groups exists in \"{community.Name}\"; nothing changed.");
        }

        var memberEmail = $"{MemberUserName}@{admin.Email![(admin.Email!.IndexOf('@') + 1)..]}";
        if (await users.FindByEmailAsync(memberEmail) is not null || await users.FindByNameAsync(MemberUserName) is not null)
        {
            return DevelopmentSeedReport.Failed($"An account {MemberUserName} <{memberEmail}> exists, but the sample groups do not; it was left alone and nothing changed.");
        }

        var member = User.Register(Guid.CreateVersion7(now), MemberUserName, memberEmail, RegistrationMethods.EmailAndPassword, emailVerified: false, now);
        member.ConfirmEmail(now);
        foreach (var validator in users.PasswordValidators)
        {
            if (!(await validator.ValidateAsync(users, member, request.Password)).Succeeded)
            {
                return DevelopmentSeedReport.Failed("Seed:Admin:Password (also the sample member's) does not meet the password rules; nothing changed.");
            }
        }

        var adminMembership = await db.CommunityMemberships.SingleOrDefaultAsync(m => m.CommunityId == community.Id && m.UserId == admin.Id, ct);
        var generalTerms = await db.TermsVersions
            .Where(t => t.ScopeKey == TermsVersion.GeneralScope)
            .OrderByDescending(t => t.Version)
            .FirstOrDefaultAsync(ct);

        var inherit = Group.Create(Guid.CreateVersion7(now), community.Id, InheritGroupName, GroupMembershipMode.Inherit, null, now).Value;
        var own = Group.Create(Guid.CreateVersion7(now), community.Id, OwnGroupName, GroupMembershipMode.Own, null, now).Value;
        var (cases, documents, images, comments) = await BuildCasesAsync(inherit.Id, own.Id, admin.Id, member.Id, now, ct);

        Succeeded(await users.CreateAsync(member, request.Password!), "Creating the sample member");
        Succeeded(await users.AddToRoleAsync(member, Roles.User), "Adding the User role");
        db.UserProfiles.Add(UserProfile.Create(member.Id, MemberFirstName, MemberFamilyName).Value);
        if (generalTerms is not null)
        {
            db.TermsAcceptances.Add(TermsAcceptance.Record(Guid.CreateVersion7(now), member.Id, generalTerms, now));
        }

        if (adminMembership is null)
        {
            db.CommunityMemberships.Add(CommunityMembership.Add(Guid.CreateVersion7(now), community.Id, admin.Id, CommunityRole.Admin, now));
            created.Add($"{admin.UserName} is an admin of \"{community.Name}\".");
        }
        else
        {
            skipped.Add($"{admin.UserName} is a {adminMembership.Role} of \"{community.Name}\" already; left alone.");
        }

        db.Groups.AddRange(inherit, own);
        db.GroupMembers.Add(GroupMember.Add(Guid.CreateVersion7(now), own.Id, member.Id, now));
        db.Cases.AddRange(cases);
        db.CaseDocuments.AddRange(documents);
        db.CaseImages.AddRange(images);
        db.Comments.AddRange(comments);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return DevelopmentSeedReport.Failed("Another seed run (or another change) was faster; sample content not created. Run seed-dev again.");
        }

        created.Add($"Groups \"{InheritGroupName}\" (Inherit) and \"{OwnGroupName}\" (Own) in \"{community.Name}\".");
        created.Add($"Account {MemberUserName} <{memberEmail}>: address confirmed, member of \"{OwnGroupName}\" only; same password as the admin.");
        created.Add($"{cases.Count} sample cases (all four publication states), {images.Count} generated images, {comments.Count} comments.");
        logger.LogInformation("Development content seed created {Cases} cases and {Images} images", cases.Count, images.Count);
        return new DevelopmentSeedReport(created, skipped);
    }

    private async Task<(List<Case> Cases, List<CaseDocument> Documents, List<CaseImage> Images, List<Comment> Comments)> BuildCasesAsync(
        Guid inheritGroupId,
        Guid ownGroupId,
        Guid adminId,
        Guid memberId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var cases = new List<Case>();
        var documents = new List<CaseDocument>();
        var images = new List<CaseImage>();
        var comments = new List<Comment>();
        for (var i = 0; i < Cases.Length; i++)
        {
            var spec = Cases[i];
            var number = i + 1;
            var enteredOn = now.AddDays(-2 * number);
            var ownerId = spec.Owner == Owner.Admin ? adminId : memberId;
            var values = new CaseValues(spec.Title, $"S-{number:000}", spec.Description, spec.Format, spec.CaseType, spec.BodySite);
            var @case = Case.Create(Guid.CreateVersion7(now), spec.InOwnGroup ? ownGroupId : inheritGroupId, ownerId, values, enteredOn, null, now).Value;
            switch (spec.State)
            {
                case CaseState.Published:
                    @case.Publish(now);
                    break;
                case CaseState.Unpublished:
                    @case.Publish(now);
                    @case.Unpublish(now);
                    break;
                case CaseState.Removed:
                    @case.Publish(now);
                    @case.Remove("Sample removal: wrong group", now);
                    break;
            }

            cases.Add(@case);
            if (spec.Blind)
            {
                db.Entry(@case).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true;
            }

            async Task AddImageAsync(ImageSpec image, CaseDocument? parent, int sortOrder, int imageNumber)
            {
                var document = CaseDocument.Image(Guid.CreateVersion7(now), @case.Id, parent, sortOrder, null).Value;
                var key = CaseImage.BlobKeyFor(@case.Id, document.Id);
                var bytes = Render(image.Format, Colours[(number + imageNumber) % Colours.Length], $"Sample {number}/{imageNumber + 1}");
                var written = await blobs.WriteAsync(key, new MemoryStream(bytes), ct);
                pendingBlobs.Add(written.StorageProfileId, key);
                documents.Add(document);
                images.Add(CaseImage.Create(document.Id, @case.Id, $"sample-{number}-{imageNumber + 1}.{image.Extension}", image.ContentType, written.Size, written.StorageProfileId, key, written.Sha256).Value);
            }

            for (var j = 0; j < spec.Images.Length; j++)
            {
                await AddImageAsync(spec.Images[j], null, j, j);
            }

            if (spec.WithFolder)
            {
                var folder = CaseDocument.Folder(Guid.CreateVersion7(now), @case.Id, null, spec.Images.Length, FolderTitle, "Synthetic folder.", null).Value;
                var subfolder = CaseDocument.Folder(Guid.CreateVersion7(now), @case.Id, folder, 1, SubfolderTitle, null, null).Value;
                documents.AddRange([folder, subfolder]);
                await AddImageAsync(Jpg, folder, 0, spec.Images.Length);
                await AddImageAsync(Png, subfolder, 0, spec.Images.Length + 1);
            }

            for (var k = 0; k < spec.Comments.Length; k++)
            {
                var (author, text) = spec.Comments[k];
                var authorId = author == Owner.Admin ? adminId : memberId;
                comments.Add(Comment.Post(Guid.CreateVersion7(now), @case.Id, null, authorId, text, enteredOn.AddHours(k + 1), TimeSpan.Zero).Value);
            }

            if (spec.LongDiscussion)
            {
                // Every fourth comment is about the case's second image, so the discussion shows the "on image" marker.
                var onImage = documents.Where(d => d.CaseId == @case.Id && d.Kind == CaseDocumentKind.Image).Skip(1).First().Id;
                for (var k = 0; k < DiscussionLines.Length; k++)
                {
                    var authorId = k % 3 == 1 ? adminId : memberId;
                    comments.Add(Comment.Post(Guid.CreateVersion7(now), @case.Id, k % 4 == 1 ? onImage : null, authorId, DiscussionLines[k], enteredOn.AddHours(k + 1), TimeSpan.Zero).Value);
                }
            }
        }

        return (cases, documents, images, comments);
    }

    internal static byte[] Render(MagickFormat format, MagickColor colour, string label)
    {
        MagickSetup.EnsureConfigured();
        using var image = new MagickImage(colour, 1024, 768);
        image.Settings.FillColor = MagickColors.White;
        image.Settings.FontPointsize = 96;
        try
        {
            image.Annotate(label, Gravity.Center);
        }
        catch (MagickException)
        {
            // A machine without any font still gets the colour field; the label is a convenience.
        }

        return image.ToByteArray(format);
    }

    private static void Succeeded(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"{operation} failed: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        }
    }
}
