using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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
using static iPath.Infrastructure.Development.DemoContent;

namespace iPath.Infrastructure.Development;

public sealed record DemoSeedRequest(bool Enabled, bool ForceDemo, string? Password, string? SlidesFolder = null);

// A value that must never reach a log or an exception text: the generated ToString of a record shows nothing of it.
public sealed record SecretText(string Value)
{
    public override string ToString() => "***";
}

// Credentials: the one-time console output, only for generated passwords of demo-viewer and demo-author (an operator-supplied one is not echoed).
// AdminPassword: the random password of demo-admin, set only when this run created the account; the command hands it out on request only.
public sealed record DemoSeedReport(
    IReadOnlyList<string> Created,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<(string UserName, string Password)> Credentials,
    string? Failure = null,
    SecretText? AdminPassword = null)
{
    public bool Succeeded => Failure is null;

    public static DemoSeedReport Failed(string reason) => new([], [], [], reason);
}

// The host's seed-demo command. Insert-only: every row it creates has an id derived from a fixed key (DemoIds), so a
// second run finds its community by id and writes nothing, and the guard decides what the database may hold. The
// rule table is the DEMO1 report (project archive). Created through the domain, saved in one unit of work; the blob files
// are written after the guard and removed again by AppDbContext when the save fails.
public sealed class DemoSeed(
    AppDbContext db,
    UserManager<User> users,
    IBlobStorage blobs,
    IPendingBlobs pendingBlobs,
    IOperationClock clock,
    UploadLimits limits,
    ILogger<DemoSeed> logger)
{
    private const string PasswordUpper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string PasswordLower = "abcdefghijkmnopqrstuvwxyz";
    private const string PasswordDigits = "23456789";
    private const string PasswordSymbols = "-_.!";

    public async Task<DemoSeedReport> RunAsync(DemoSeedRequest request, CancellationToken ct)
    {
        if (await RefusalAsync(request, ct) is { } refusal)
        {
            return DemoSeedReport.Failed(refusal);
        }

        var communityId = DemoIds.Of("community");
        if (await db.Communities.AnyAsync(c => c.Id == communityId, ct))
        {
            return await AddMissingSlidesAsync(request, ct);
        }

        var now = clock.UtcNow;
        var accounts = new List<(UserSpec Spec, User User, string Password)>();
        foreach (var spec in Users)
        {
            var password = spec.UserName == AdminUserName || string.IsNullOrEmpty(request.Password) ? GeneratePassword() : request.Password;
            var user = User.Register(DemoIds.Of($"user/{spec.UserName}"), spec.UserName, EmailOf(spec.UserName), RegistrationMethods.EmailAndPassword, emailVerified: false, now);
            user.ConfirmEmail(now);
            foreach (var validator in users.PasswordValidators)
            {
                if (!(await validator.ValidateAsync(users, user, password)).Succeeded)
                {
                    return DemoSeedReport.Failed(spec.UserName == AdminUserName
                        ? "The generated password of demo-admin does not meet the configured password rules (Identity settings); nothing changed."
                        : "Demo:Password does not meet the password rules; nothing changed.");
                }
            }

            accounts.Add((spec, user, password));
        }

        var community = Community.Create(communityId, new CommunityValues(CommunityName, "Synthetic demo content.", CommunitySlug, "A demo community with made-up teaching cases.", AcceptsRegistrations: false), now).Value;
        community.SetSlideScanUpload(true, now); // WSI1: the demo holds slides, so its community starts with Slide Scan upload on (only when the seed creates it).
        var groups = new Dictionary<In, Group>
        {
            [In.Open] = Group.Create(DemoIds.Of("group/open"), communityId, OpenGroupName, GroupMembershipMode.Inherit, null, now).Value,
            [In.Panel] = Group.Create(DemoIds.Of("group/panel"), communityId, PanelGroupName, GroupMembershipMode.Own, null, now).Value,
            [In.Club] = Group.Create(DemoIds.Of("group/club"), communityId, ClubGroupName, GroupMembershipMode.Own, null, now).Value,
        };
        var admin = accounts[0].User.Id;
        var author = accounts[1].User.Id;
        var viewer = accounts[2].User.Id;
        var (cases, documents, images, comments) = await BuildCasesAsync(groups, new Dictionary<Who, Guid> { [Who.Admin] = admin, [Who.Author] = author }, now, ct);
        var skipped = new List<string>();
        var slides = await BuildSlidesAsync(request, groups[In.Open].Id, author, admin, now, skipped, ct);
        cases.AddRange(slides.Cases);
        documents.AddRange(slides.Documents);
        images.AddRange(slides.Images);
        comments.AddRange(slides.Comments);
        if (slides.Cases.Count == 0)
        {
            comments.AddRange(FreshComments(DemoIds.Of($"case/{FreshCommentsCaseNumber}"), $"case/{FreshCommentsCaseNumber}", admin, now));
        }

        foreach (var (spec, user, password) in accounts)
        {
            Succeeded(await users.CreateAsync(user, password), "Creating a demo account");
            Succeeded(await users.AddToRoleAsync(user, Roles.User), "Adding the User role");
            db.UserProfiles.Add(UserProfile.Create(user.Id, spec.FirstName, spec.FamilyName).Value);
            db.CommunityMemberships.Add(CommunityMembership.Add(DemoIds.Of($"membership/{spec.UserName}"), communityId, user.Id, CommunityRole.Member, now));
        }

        db.Communities.Add(community);
        db.Groups.AddRange(groups.Values);
        foreach (var group in groups.Keys)
        {
            db.GroupMembers.Add(GroupMember.Create(DemoIds.Of($"groupmember/{group}/{admin}"), groups[group].Id, admin, GroupRole.Moderator, false, null, now).Value);
        }

        foreach (var (group, member) in new[] { (In.Panel, author), (In.Club, author), (In.Club, viewer) })
        {
            db.GroupMembers.Add(GroupMember.Add(DemoIds.Of($"groupmember/{group}/{member}"), groups[group].Id, member, now));
        }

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
            return DemoSeedReport.Failed("The seed could not be saved (another seed run or change at the same time, or a missing demo group or account); no rows were written by this run. Run seed-demo again.");
        }

        logger.LogInformation("Demo seed created {Cases} cases, {Images} images and {Accounts} accounts", cases.Count, images.Count, accounts.Count);
        var created = new List<string>
        {
            $"Community \"{CommunityName}\" (slug {CommunitySlug}) with {groups.Count} groups.",
            $"Accounts {string.Join(", ", accounts.Select(a => $"{a.Spec.UserName} <{EmailOf(a.Spec.UserName)}>"))}.",
            $"{cases.Count} cases, {images.Count} generated images, {comments.Count} comments.",
        };
        if (slides.Cases.Count > 0)
        {
            created.Add($"{slides.Cases.Count} slide cases with {slides.Comments.Count} fresh comments.");
        }

        var credentials = string.IsNullOrEmpty(request.Password)
            ? accounts.Where(a => a.Spec.UserName != AdminUserName).Select(a => (a.Spec.UserName, a.Password)).ToList()
            : [];
        return new DemoSeedReport(created, skipped, credentials, AdminPassword: new SecretText(accounts.Single(a => a.Spec.UserName == AdminUserName).Password));
    }

    // A demo that exists already gains only the slide cases it lacks (a slide zip put into the folder later); nothing else is touched.
    private async Task<DemoSeedReport> AddMissingSlidesAsync(DemoSeedRequest request, CancellationToken ct)
    {
        var admin = DemoIds.Of($"user/{AdminUserName}");
        var author = DemoIds.Of($"user/{AuthorUserName}");
        var skipped = new List<string>();
        var slides = await BuildSlidesAsync(request, DemoIds.Of("group/open"), author, admin, clock.UtcNow, skipped, ct);
        if (slides.Cases.Count == 0)
        {
            return new DemoSeedReport([], skipped, []);
        }

        db.Cases.AddRange(slides.Cases);
        db.CaseDocuments.AddRange(slides.Documents);
        db.CaseImages.AddRange(slides.Images);
        db.Comments.AddRange(slides.Comments);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return DemoSeedReport.Failed("The seed could not be saved (another seed run or change at the same time, or a missing demo group or account); no rows were written by this run. Run seed-demo again.");
        }

        logger.LogInformation("Demo seed added {Cases} slide cases", slides.Cases.Count);
        return new DemoSeedReport([$"{slides.Cases.Count} slide cases with {slides.Comments.Count} fresh comments."], skipped, []);
    }

    private sealed record SlideContent(List<Case> Cases, List<CaseDocument> Documents, List<CaseImage> Images, List<Comment> Comments);

    // Every *.dzi.zip of the folder that has no case yet: a published case of demo-author in the open group with the slide as its one
    // Wsi file. The seed does what the upload does (blob, structure check, document and file rows) but not its size limits: a demo host
    // keeps the upload limits small on purpose and its slides are larger. The id of the case comes from the file name (the marker).
    private async Task<SlideContent> BuildSlidesAsync(DemoSeedRequest request, Guid groupId, Guid author, Guid admin, DateTimeOffset now, List<string> skipped, CancellationToken ct)
    {
        var content = new SlideContent([], [], [], []);
        if (string.IsNullOrWhiteSpace(request.SlidesFolder) || !Directory.Exists(request.SlidesFolder))
        {
            return content;
        }

        var paths = Directory.EnumerateFiles(request.SlidesFolder, "*.dzi.zip").Order(StringComparer.Ordinal).ToList();
        for (var i = 0; i < paths.Count; i++)
        {
            var fileName = Path.GetFileName(paths[i]);
            var name = fileName[..^".dzi.zip".Length];
            var caseId = DemoIds.Of($"slide/{name}");
            if (await db.Cases.AnyAsync(c => c.Id == caseId, ct))
            {
                continue;
            }

            await using var file = File.OpenRead(paths[i]);
            if (DziZip.Inspect(file, limits.UncompressedLimit) is null)
            {
                skipped.Add($"{fileName}: not a valid .dzi.zip (or it unpacks to more than Files:MaxUncompressedBytes); skipped.");
                continue;
            }

            file.Position = 0;
            var documentId = DemoIds.Of($"slide/{name}/file");
            var key = CaseImage.BlobKeyFor(caseId, documentId);
            var written = await blobs.WriteAsync(key, file, ct);
            pendingBlobs.Add(written.StorageProfileId, key);
            var values = new CaseValues($"Demo slide {i + 1} · {(name.Length > 100 ? name[..100] : name)}", $"DEMO-S{i + 1:00}", SlideDescription, DescriptionFormat.Plain, "Histology", null);
            var @case = Case.Create(caseId, groupId, author, values, now.AddHours(-SlideEnteredHoursAgo), null, now).Value;
            @case.Publish(now);
            content.Cases.Add(@case);
            content.Documents.Add(CaseDocument.StoredFile(CaseDocumentKind.Wsi, documentId, caseId, null, 0, null).Value);
            content.Images.Add(CaseImage.CreateFile(documentId, caseId, fileName, "application/zip", written.Size, written.StorageProfileId, key, written.Sha256).Value);
            content.Comments.AddRange(FreshComments(caseId, $"slide/{name}", admin, now));
        }

        return content;
    }

    // demo-admin comments posted at seed time minus 3 and 1 hours, so demo-viewer finds the case new with two new comments.
    private static IEnumerable<Comment> FreshComments(Guid caseId, string key, Guid admin, DateTimeOffset now) =>
        FreshCommentTexts.Select((text, k) => Comment.Post(DemoIds.Of($"{key}/comment/fresh/{k}"), caseId, null, admin, text, now.AddHours(k == 0 ? -3 : -1), TimeSpan.Zero).Value);

    // The guard: why the command must not run, or null. Reads only.
    private async Task<string?> RefusalAsync(DemoSeedRequest request, CancellationToken ct)
    {
        if (!request.Enabled)
        {
            return "seed-demo runs only when Demo:Enabled is true (off by default; set it on a demo host only); nothing changed.";
        }

        var imported = await db.LegacyImportRuns.AnyAsync(ct)
            || await db.Users.AnyAsync(u => u.ImportedOn != null, ct)
            || await db.Communities.AnyAsync(c => c.ImportedOn != null, ct)
            || await db.Groups.AnyAsync(g => g.ImportedOn != null, ct)
            || await db.Cases.AnyAsync(c => c.ImportedOn != null, ct)
            || await db.Comments.AnyAsync(c => c.ImportedOn != null, ct);
        if (imported)
        {
            return "This database holds legacy-imported data; seed-demo never runs here, not even with --force-demo. Nothing changed.";
        }

        var demoUserIds = Users.Select(u => DemoIds.Of($"user/{u.UserName}")).ToList();
        if (!request.ForceDemo && await db.Users.AnyAsync(u => !demoUserIds.Contains(u.Id), ct))
        {
            return "This database holds accounts that are not demo accounts; seed-demo refuses. On a demo host that has its own operator account, add --force-demo. Nothing changed.";
        }

        var communityId = DemoIds.Of("community");
        if (await db.Cases.AnyAsync(c => !demoUserIds.Contains(c.OwnerId), ct))
        {
            return "This database holds cases of accounts that are not demo accounts (real content); seed-demo refuses, also with --force-demo. Nothing changed.";
        }

        var defaultCommunity = (await db.SystemSettings.SingleOrDefaultAsync(ct))?.DefaultCommunityId;
        if (defaultCommunity is not null && defaultCommunity != communityId)
        {
            return "The default community is not the demo community (this looks like a real installation); seed-demo refuses, also with --force-demo. Nothing changed.";
        }

        if (await db.Communities.AnyAsync(c => c.Slug == CommunitySlug && c.Id != communityId, ct))
        {
            return $"A community that is not the demo community has the slug {CommunitySlug}; nothing changed.";
        }

        foreach (var spec in Users)
        {
            var id = DemoIds.Of($"user/{spec.UserName}");
            var byName = await users.FindByNameAsync(spec.UserName);
            var byEmail = await users.FindByEmailAsync(EmailOf(spec.UserName));
            if ((byName is not null && byName.Id != id) || (byEmail is not null && byEmail.Id != id))
            {
                return $"An account that is not the demo account has the name or address of {spec.UserName}; it was left alone and nothing changed.";
            }
        }

        return null;
    }

    private async Task<(List<Case> Cases, List<CaseDocument> Documents, List<CaseImage> Images, List<Comment> Comments)> BuildCasesAsync(
        Dictionary<In, Group> groups,
        Dictionary<Who, Guid> owners,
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
            var enteredOn = now.AddDays(-3 * number);
            var values = new CaseValues(spec.Title, $"DEMO-{number:000}", spec.Description, DescriptionFormat.Plain, spec.CaseType, spec.BodySite);
            var @case = Case.Create(DemoIds.Of($"case/{number}"), groups[spec.Group].Id, owners[spec.Owner], values, enteredOn, null, now).Value;
            if (spec.State == CaseState.Published)
            {
                @case.Publish(now);
            }

            cases.Add(@case);
            for (var j = 0; j < spec.Images.Length; j++)
            {
                var image = spec.Images[j];
                var document = CaseDocument.Image(DemoIds.Of($"case/{number}/image/{j}"), @case.Id, null, j, null).Value;
                var key = CaseImage.BlobKeyFor(@case.Id, document.Id);
                var bytes = DevelopmentContentSeed.Render(image.Format, new MagickColor(image.Colour), $"Demo {number}/{j + 1}");
                var written = await blobs.WriteAsync(key, new MemoryStream(bytes), ct);
                pendingBlobs.Add(written.StorageProfileId, key);
                documents.Add(document);
                images.Add(CaseImage.Create(document.Id, @case.Id, $"demo-{number}-{j + 1}.{image.Extension}", image.ContentType, written.Size, written.StorageProfileId, key, written.Sha256).Value);
            }

            for (var k = 0; k < spec.Comments.Length; k++)
            {
                var (author, text) = spec.Comments[k];
                comments.Add(Comment.Post(DemoIds.Of($"case/{number}/comment/{k}"), @case.Id, null, owners[author], text, enteredOn.AddHours(k + 1), TimeSpan.Zero).Value);
            }
        }

        return (cases, documents, images, comments);
    }

    private static string GeneratePassword()
    {
        var chars = new List<char> { Pick(PasswordUpper), Pick(PasswordLower), Pick(PasswordDigits), Pick(PasswordSymbols) };
        var all = PasswordUpper + PasswordLower + PasswordDigits;
        while (chars.Count < 20)
        {
            chars.Add(Pick(all));
        }

        RandomNumberGenerator.Shuffle(CollectionsMarshal.AsSpan(chars));
        return new string([.. chars]);

        static char Pick(string alphabet) => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
    }

    private static void Succeeded(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"{operation} failed: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        }
    }
}

// The marker: a fixed id per key, the same on every database, so "is this row ours" is an id comparison.
public static class DemoIds
{
    public static Guid Of(string key)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes($"ipath-demo/{key}"))[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
