using iPath.Application.TaskAssignments;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.ValueSets;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// City: from the profile, as the old iPath showed the sender's place next to the name; null when not filled in.
// UserName: the user name as before, but never one that looks like an address (N1b rule A1, the architect's S6): then the full name, and
// null when there is none (the UI says "iPath user").
public sealed record PersonDto(Guid UserId, string? UserName, string? City);

public sealed record ThumbnailLinksDto(string Small, string Medium, string Large);

// A stored file of the case (F1): an image, a slide (Wsi) or any other file (Kind). Original: for an image the inline
// address; for the others the download address. Download: always the attachment address (never rendered in the page).
// Thumbnails: not for a File. Position: the image's place in CaseDto.Images; 0 for a Wsi or a File.
// Sha256 (UPLINK1, G4): the SHA-256 of the stored original as the server computed it while the bytes arrived, lower-case hex; the same value as the ETag of GET /api/files/{id}
// (without the quotes). null for a file with no original (an import row waiting for its file).
public sealed record CaseImageDto(
    Guid Id,
    int Position,
    string OriginalFileName,
    string ContentType,
    long Size,
    string Original,
    ThumbnailLinksDto? Thumbnails,
    bool Available,
    CaseDocumentKind Kind,
    string Download,
    string? Sha256 = null);

public sealed record ExternalSlideDto(string Url, string Host);

// One node of the case's document tree. Folder: Title, Description (plain text) and Children. Image: Image (the same
// shape and position as in CaseDto.Images) and no children. Wsi and File: File (the same shape, position 0). Image, Wsi and
// File: Title and Description are the optional ones the editors gave the file (V1a). ExternalSlide:
// Title (may be null) and ExternalSlide.
public sealed record CaseDocumentDto(
    Guid Id,
    CaseDocumentKind Kind,
    string? Title,
    string? Description,
    CaseImageDto? Image,
    IReadOnlyList<CaseDocumentDto> Children,
    ExternalSlideDto? ExternalSlide,
    CaseImageDto? File = null,
    string? Stain = null,
    string? Magnification = null);

// Locked (D1): the author locked it or its grace time has ended (in a blind case only a locked opinion counts).
// CanEdit / EditableUntil / CanLock: what the caller may do with it (CommentRights). IsDraft and PublishAt (CGRACE1): the caller's own comment while its grace
// time runs: only its author sees it until PublishAt, when it is published (nobody else ever gets a draft). Both are the defaults on every other comment.
public sealed record CommentDto(
    Guid Id,
    PersonDto Author,
    string Text,
    DateTimeOffset PostedOn,
    Guid? DocumentId,
    bool Locked,
    bool CanEdit,
    DateTimeOffset? EditableUntil,
    bool CanLock,
    CommentType? Type = null,
    bool Removed = false,
    CommentRemover? RemovedBy = null,
    bool CanDelete = false,
    string? MorphologyCode = null,
    CommentFormDto? Form = null,
    ViewRegion? ViewRegion = null,
    DateTimeOffset? PublishAt = null)
{
    public bool IsDraft => PublishAt is not null;

    // K1a: a tombstone has no text and no type (the row keeps the type, a read never sends it).
    public static CommentDto From(Comment comment, PersonDto author, bool locked, CommentRights rights, CommentFormDto? form = null) =>
        new(comment.Id, author, comment.Text, comment.PostedOn, comment.DocumentId, locked, rights.Edit, rights.EditableUntil, rights.Lock,
            comment.IsRemoved ? null : comment.Type, comment.IsRemoved, comment.RemovedBy, rights.Delete, comment.IsRemoved ? null : comment.MorphologyCode, form, comment.IsRemoved ? null : comment.View, rights.PublishAt);
}

// Description: Plain → text, LegacyHtml → HTML already sanitised on the server (allow-list). Images: every image of the
// tree, depth-first (CaseDocumentTree.DepthFirst). Documents: the tree from the root. Cover: CaseDocumentTree.Cover.
// Comments: oldest first, the ones the caller sees (ContentAccess.VisibleComments), CommentCount their number. Blind
// opinions (D1): BlindOpinions marks the case; CommentsHidden: the caller has no locked opinion yet, so sees only their
// own; HiddenOpinionCount: the others' locked opinions the caller does not see; CanRevealOpinions: the caller may ask
// for them (POST .../hidden-opinions). CanComment: the case is published and the caller sees it. Version: what an
// edit names (CE1, optimistic concurrency). Can: what the caller may do with the case (ContentAccess.RightsAsync).
// AddSlides (WSI1): the caller may add files and Slide Scan upload is on for the case's group (the upload link and the Slide Converter need it; a browser upload of a slide is refused without it).
// BSQ1: one stored body site qualifier; Title is filled where the server resolves it (lists in the asked language).
public sealed record BodySiteQualifierDto(string Axis, string Code, string System, string? Title = null);

public sealed record CaseRightsDto(bool Edit, bool AddImages, bool Publish, bool Unpublish, bool Discard, bool ChangeBlindOpinions, bool AddSlides = false)
{
    // ChangeBlindOpinions: whoever may edit, unless the group never offers the switch; a case that is still on can always be
    // switched off (the UI then offers only that).
    public static CaseRightsDto From(CaseRights rights, BlindOpinionsMode groupMode, bool caseIsBlind, bool slideScanUpload = false) =>
        new(rights.Edit, rights.AddImages, rights.Publish, rights.Unpublish, rights.Discard, rights.Edit && (groupMode != BlindOpinionsMode.Never || caseIsBlind), rights.AddImages && slideScanUpload);
}

public sealed record CaseDto(
    Guid Id,
    Guid GroupId,
    string GroupName,
    Guid CommunityId,
    string CommunityName,
    string Title,
    string? Subtitle,
    string? AccessionNo,
    string? Description,
    DescriptionFormat DescriptionFormat,
    string? CaseType,
    string? BodySiteCode,
    string? LegacyType,
    CaseState State,
    string? RemovalReason,
    DateTimeOffset EnteredOn,
    DateTimeOffset? PublishedOn,
    PersonDto Owner,
    IReadOnlyList<CaseImageDto> Images,
    IReadOnlyList<CommentDto> Comments,
    int CommentCount,
    bool CommentsHidden,
    bool BlindOpinions,
    int HiddenOpinionCount,
    bool CanRevealOpinions,
    bool CanComment,
    Guid? CoverImageId,
    IReadOnlyList<CaseDocumentDto> Documents,
    int Version,
    CaseRightsDto Can,
    BlindOpinionsMode GroupBlindOpinions,
    IReadOnlyList<CommentType>? WritableCommentTypes = null,
    IReadOnlyList<CommentType>? CommentMorphology = null,
    IReadOnlyList<CommentFormVersionDto>? CommentForms = null,
    ValueSetChoiceDto? ValueSets = null,
    CaseTasksDto? Tasks = null,
    bool ShowCaseType = true,
    bool ShowSubtitle = true,
    IReadOnlyList<BodySiteQualifierDto>? BodySiteQualifiers = null);

// Every address handed out is built from App:PublicBaseUrl, never from the request.
public static class ContentLinks
{
    public static string Original(AccountSettings settings, Guid imageId) =>
        new Uri(settings.PublicBaseUrl, $"api/images/{imageId}").ToString();

    public static string Thumbnail(AccountSettings settings, Guid imageId, ThumbnailSize size) =>
        new Uri(settings.PublicBaseUrl, $"api/images/{imageId}/thumbnails/{ThumbnailSizes.Name(size)}").ToString();

    public static string Download(AccountSettings settings, Guid id) =>
        new Uri(settings.PublicBaseUrl, $"api/files/{id}").ToString();

    public static ThumbnailLinksDto Thumbnails(AccountSettings settings, Guid imageId) => new(
        Thumbnail(settings, imageId, ThumbnailSize.Small),
        Thumbnail(settings, imageId, ThumbnailSize.Medium),
        Thumbnail(settings, imageId, ThumbnailSize.Large));
}

internal static class People
{
    public const string UnknownUserName = "(unknown)";

    public static async Task<Dictionary<Guid, PersonDto>> LoadAsync(
        UserManager<User> users,
        IAppDbContext db,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        var accounts = await users.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.UserName })
            .ToListAsync(ct);
        var profiles = await db.UserProfiles.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Data.City, p.Data.FirstName, p.Data.FamilyName })
            .ToDictionaryAsync(p => p.Id, ct);
        return accounts.ToDictionary(a => a.Id, a =>
        {
            var profile = profiles.GetValueOrDefault(a.Id);
            var name = PersonNames.ShownUserName(a.UserName, profile?.FirstName, profile?.FamilyName);
            return new PersonDto(a.Id, name, profile?.City);
        });
    }

    public static PersonDto Of(Dictionary<Guid, PersonDto> people, Guid id) =>
        people.GetValueOrDefault(id) ?? new PersonDto(id, UnknownUserName, null);
}

// A case the caller may not see answers 404, like a case that does not exist.
public sealed record GetCase(Guid CaseId) : IQuery<Result<CaseDto, Error>>;

public static class GetCaseHandler
{
    public static async Task<Result<CaseDto, Error>> Handle(
        GetCase query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        AccountSettings settings,
        ILegacyHtmlSanitizer sanitizer,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return await CaseReader.ReadAsync(actor.Value, query.CaseId, false, users, db, settings, sanitizer, clock, ct);
    }
}

// The one builder of the case answer, behind GET /api/cases/{id} and the sync (MOB3), so the phone stores exactly what the case page shows. forSync
// leaves out what a phone cannot use: comment forms and their answers, the value-set choice, the writable and the morphology comment types.
internal static class CaseReader
{
    public static async Task<Result<CaseDto, Error>> ReadAsync(
        Actor actor,
        Guid caseId,
        bool forSync,
        UserManager<User> users,
        IAppDbContext db,
        AccountSettings settings,
        ILegacyHtmlSanitizer sanitizer,
        IOperationClock clock,
        CancellationToken ct)
    {
        var found = await ContentAccess.ViewableCases(db, actor)
            .AsNoTracking()
            .Where(c => c.Id == caseId)
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => new { Case = c, Group = g })
            .Join(db.Communities, x => x.Group.CommunityId, m => m.Id, (x, m) => new { x.Case, x.Group, Community = m })
            .SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var c = found.Case;
        var rights = await ContentAccess.RightsAsync(db, actor, c, ct);
        var documents = await db.CaseDocuments.AsNoTracking().Where(d => d.CaseId == c.Id).ToListAsync(ct);
        var files = await db.CaseImages.AsNoTracking().Where(i => i.CaseId == c.Id).ToDictionaryAsync(i => i.Id, ct);
        var ordered = CaseDocumentTree.DepthFirst(documents);
        var images = ordered
            .Where(d => d.Kind == CaseDocumentKind.Image && files.ContainsKey(d.Id))
            .Select((d, index) => ImageDto(files[d.Id], index + 1, settings))
            .ToList();
        var imageDtos = images.ToDictionary(i => i.Id);
        var fileDtos = ordered
            .Where(d => d.Kind is CaseDocumentKind.Wsi or CaseDocumentKind.File && files.ContainsKey(d.Id))
            .ToDictionary(d => d.Id, d => CaseFiles.Dto(files[d.Id], d.Kind, 0, settings));
        var now = clock.UtcNow;
        var viewerId = actor.UserId;
        var comments = await ContentAccess.VisibleComments(db, viewerId, now).AsNoTracking()
            .Where(m => m.CaseId == c.Id)
            .OrderBy(m => m.PostedOn)
            .ThenBy(m => m.Id)
            .ToListAsync(ct);
        var blind = c.CommentsHiddenUntilOwnComment;
        var hiddenCount = await ContentAccess.HiddenOpinionCountAsync(db, c, viewerId, now, ct);
        var hidden = blind && !comments.Any(m => m.AuthorId == viewerId && !m.IsImportedImageComment && m.RemovedBy != CommentRemover.Author);
        var manages = await ContentAccess.ManagesAsync(db, actor, c, ct);
        var published = c.State == CaseState.Published;
        var people = await People.LoadAsync(users, db, comments.Select(m => m.AuthorId).Append(c.OwnerId).Distinct().ToList(), ct);
        var description = c.Description is { } text && c.DescriptionFormat == DescriptionFormat.LegacyHtml
            ? sanitizer.Sanitize(text)
            : c.Description;
        var responses = forSync ? new Dictionary<Guid, CommentResponse>() : await CommentForms.OfAsync(db, comments.Where(m => !m.IsRemoved).Select(m => m.Id).ToList(), ct);
        var inGroup = await ContentAccess.VisibleCases(db, actor).AnyAsync(v => v.Id == c.Id, ct);
        var writable = published && inGroup && !forSync ? await CommentTypes.WritableAsync(db, actor, c, found.Community.Id, ct) : [];
        return new CaseDto(
            c.Id,
            found.Group.Id,
            found.Group.Name,
            found.Community.Id,
            found.Community.Name,
            c.Title,
            c.Subtitle,
            c.AccessionNo,
            description,
            c.DescriptionFormat,
            c.CaseType,
            c.BodySiteCode,
            c.LegacyType,
            c.State,
            c.RemovalReason,
            c.EnteredOn,
            c.PublishedOn,
            People.Of(people, c.OwnerId),
            images,
            comments.Select(m => CommentViews.Dto(m, People.Of(people, m.AuthorId), viewerId, manages, blind, published && inGroup, now, responses.GetValueOrDefault(m.Id))).ToList(),
            comments.Count(m => !m.IsRemoved),
            hidden,
            blind,
            hiddenCount,
            blind && manages && hiddenCount > 0,
            published && inGroup,
            CaseDocumentTree.Cover(documents),
            Tree(documents, imageDtos, fileDtos),
            c.Version,
            CaseRightsDto.From(rights, found.Group.BlindOpinions, c.CommentsHiddenUntilOwnComment, SlideScanSetting.Effective(found.Group, found.Community)),
            found.Group.BlindOpinions,
            writable,
            forSync ? null : CommentTypes.MorphologyTypes(found.Group, found.Community, writable),
            forSync ? null : await CommentForms.VersionsAsync(db, found.Group.Id, responses.Values, ct),
            forSync ? null : ValueSetChoiceDto.Of(found.Group, found.Community),
            forSync ? null : await TaskViews.OfCaseAsync(db, users, actor, c, EffectiveTaskSettings.Of(found.Group, found.Community), inGroup, ct),
            CaseFieldSetting.ShowCaseType(found.Group, found.Community),
            CaseFieldSetting.ShowSubtitle(found.Group, found.Community),
            c.BodySiteQualifiers.Select(q => new BodySiteQualifierDto(q.Axis, q.Code, q.System)).ToList());
    }

    private static CaseImageDto ImageDto(CaseImage image, int position, AccountSettings settings) =>
        CaseFiles.Dto(image, CaseDocumentKind.Image, position, settings);

    // A node of a stored kind whose file row is missing is left out, as in the flat list.
    private static List<CaseDocumentDto> Tree(List<CaseDocument> documents, Dictionary<Guid, CaseImageDto> images, Dictionary<Guid, CaseImageDto> files)
    {
        var children = documents.ToLookup(d => d.ParentId);
        List<CaseDocumentDto> Level(Guid? parentId) => children[parentId]
            .OrderBy(d => d.SortOrder)
            .ThenBy(d => d.Id)
            .Where(d => d.Kind switch
            {
                CaseDocumentKind.Image => images.ContainsKey(d.Id),
                CaseDocumentKind.Wsi or CaseDocumentKind.File => files.ContainsKey(d.Id),
                _ => true,
            })
            .Select(d => d.Kind switch
            {
                CaseDocumentKind.Image => new CaseDocumentDto(d.Id, d.Kind, d.Title, d.Description, images[d.Id], [], null, null, d.Stain, d.Magnification),
                CaseDocumentKind.Wsi or CaseDocumentKind.File => new CaseDocumentDto(d.Id, d.Kind, d.Title, d.Description, null, [], null, files[d.Id], d.Stain, d.Magnification),
                CaseDocumentKind.ExternalSlide => new CaseDocumentDto(d.Id, d.Kind, d.Title, null, null, [], new ExternalSlideDto(d.Url!, d.Host!)),
                _ => new CaseDocumentDto(d.Id, d.Kind, d.Title, d.Description, null, Level(d.Id), null),
            })
            .ToList();
        return Level(null);
    }
}

internal static class CaseFiles
{
    public static CaseImageDto Dto(CaseImage file, CaseDocumentKind kind, int position, AccountSettings settings) => new(
        file.Id,
        position,
        file.OriginalFileName,
        file.ContentType,
        file.Size,
        kind == CaseDocumentKind.Image ? ContentLinks.Original(settings, file.Id) : ContentLinks.Download(settings, file.Id),
        kind == CaseDocumentKind.File ? null : ContentLinks.Thumbnails(settings, file.Id),
        file.HasServableOriginal,
        kind,
        ContentLinks.Download(settings, file.Id),
        file.ContentHash);
}
