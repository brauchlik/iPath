using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using iPath.Application.Accounts;
using iPath.Application.Groups;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.TaskAssignments;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace iPath.Infrastructure.Files.Drive;

// STORE3: the content of case.json, the backup written into the case folder of a profile with a readable layout. The schema is documented in
// docs/design/case-json-backup.md; the property ORDER of these records is the order in the file, and every property is always written (null as null),
// so an algorithm reading the files sees one shape. Times are ISO-8601 UTC, ids are strings.
// What it holds: everything the database keeps ABOUT THE CASE, comments hidden by blind opinions included (flagged `hidden`). What it never holds: e-mail
// addresses, password or token hashes, secrets, 2FA data, notification and message data, other cases, account settings.
public static class CaseJson
{
    public const int SchemaVersion = 1;

    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    public static string? Time(DateTimeOffset? value) => value is { } v ? Time(v) : null;

    public static byte[] Serialize(CaseJsonDocument document) => System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document, Options) + "\n");

    public static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
}

public sealed record CaseJsonDocument(
    int SchemaVersion,
    string CaseId,
    CaseJsonRef Community,
    CaseJsonRef Group,
    CaseJsonPerson? Owner,
    CaseJsonCase Case,
    IReadOnlyList<CaseJsonFile> Files,
    IReadOnlyList<CaseJsonComment> Comments,
    IReadOnlyList<CaseJsonResponse> Forms,
    IReadOnlyList<CaseJsonTask> Tasks,
    IReadOnlyList<CaseJsonHistory> History);

public sealed record CaseJsonRef(string Id, string Name);

// User name as iPath shows it (never an e-mail address: for such an account the name of the person is shown) and the person's name; both null when unknown.
public sealed record CaseJsonPerson(string Id, string? UserName, string? DisplayName);

public sealed record CaseJsonBodySite(string Code, string? Title, IReadOnlyList<CaseJsonBodySiteQualifier> Qualifiers);

public sealed record CaseJsonBodySiteQualifier(string Axis, string Code, string System, string? Title);

public sealed record CaseJsonCase(
    string State,
    string Title,
    string? Subtitle,
    string? AccessionNo,
    string? Description,
    string DescriptionFormat,
    string? LegacyDescriptionHtml,
    string? CaseType,
    string? LegacyType,
    CaseJsonBodySite? BodySite,
    bool BlindOpinions,
    bool LegacyAllowAdd,
    int? LegacyId,
    string EnteredOn,
    string? PublishedOn,
    string? TrashedOn,
    string? RemovalReason,
    string? ImportedOn,
    string CreatedOn,
    string? CreatedBy,
    string ModifiedOn,
    string? ModifiedBy,
    int Version);

public sealed record CaseJsonFile(
    string Id,
    string? ParentId,
    string Kind,
    int SortOrder,
    string? FileName,
    string? ContentType,
    long? Size,
    string? Sha256,
    string? StorageProfile,
    string? ImportStatus,
    string? DriveName,
    string? Title,
    string? Description,
    string? Stain,
    string? Magnification,
    string? Url,
    string? Host,
    int? LegacyId,
    string CreatedOn,
    string ModifiedOn);

public sealed record CaseJsonComment(
    string Id,
    string? FileId,
    CaseJsonPerson? Author,
    string Type,
    string Text,
    string PostedOn,
    string EditableUntil,
    string? LockedOn,
    string? RemovedOn,
    string? RemovedBy,
    string? MorphologyCode,
    JsonElement? View,
    bool Hidden,
    string? HiddenReason,
    string? LegacyType,
    int? LegacyStatus,
    int? LegacyId,
    string? ImportedOn,
    string CreatedOn,
    string ModifiedOn,
    IReadOnlyList<CaseJsonResponse> Forms);

// A questionnaire response exactly as stored (FHIR QuestionnaireResponse), embedded as JSON; Raw only when the stored text is not valid JSON.
public sealed record CaseJsonResponse(string QuestionnaireId, string? QuestionnaireName, string VersionId, int? VersionNumber, string CreatedOn, string ModifiedOn, JsonElement? Response, string? Raw);

public sealed record CaseJsonTask(
    string Id,
    string Type,
    string Mode,
    string State,
    CaseJsonPerson? Assignee,
    CaseJsonPerson? Assigner,
    string? Note,
    string? DeadlineOn,
    int Attempt,
    string CreatedOn,
    string? AcceptedOn,
    string? ClosedOn,
    CaseJsonPerson? ClosedBy,
    string? Reason);

// The audit entries about the case as stored: what, when, by whom (an id), and the payload (ids and field names, as the audit table keeps it).
public sealed record CaseJsonHistory(string OccurredOn, string Action, string? ActorId, JsonElement? Payload);

// Builds the document from the live rows of one case. Null: the case (or its group) is gone.
public sealed class CaseJsonBuilder(IValueSetCatalog valueSets, TimeProvider time)
{
    public async Task<CaseJsonDocument?> BuildAsync(AppDbContext db, Guid caseId, string? profileId, CancellationToken ct)
    {
        var @case = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == caseId, ct);
        if (@case is null)
        {
            return null;
        }

        var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == @case.GroupId, ct);
        var community = group is null ? null : await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == group.CommunityId, ct);
        if (group is null || community is null)
        {
            return null;
        }

        var documents = await db.CaseDocuments.AsNoTracking().Where(d => d.CaseId == caseId).ToListAsync(ct);
        var images = (await db.CaseImages.AsNoTracking().Where(i => i.CaseId == caseId).ToListAsync(ct)).ToDictionary(i => i.Id);
        var driveNames = profileId is null
            ? []
            : await db.Set<ExternalBlob>().AsNoTracking().Where(b => b.ProfileId == profileId && b.BlobKey.StartsWith($"cases/{caseId:N}/")).ToDictionaryAsync(b => b.BlobKey, b => b.Name, ct);
        // CGRACE1: the backup holds no draft (a comment still in its grace time, nobody's, its author's neither) and no comment its author deleted as a draft; the
        // change is queued when the comment is published (the job's save). The audit entries of such a comment stay out too (below).
        var now = time.GetUtcNow();
        var comments = await ContentAccess.NotDrafts(db.Comments, Guid.Empty, now).AsNoTracking().Where(c => c.CaseId == caseId).OrderBy(c => c.PostedOn).ThenBy(c => c.Id).ToListAsync(ct);
        var commentIds = comments.Select(c => c.Id).ToList();
        var commentForms = await db.CommentResponses.AsNoTracking().Where(r => commentIds.Contains(r.CommentId)).ToListAsync(ct);
        var responses = await db.QuestionnaireResponses.AsNoTracking().Where(r => r.CaseId == caseId).ToListAsync(ct);
        var tasks = await db.TaskAssignments.AsNoTracking().Where(t => t.CaseId == caseId).OrderBy(t => t.CreatedOn).ThenBy(t => t.Id).ToListAsync(ct);
        var published = comments.Select(c => c.Id).ToHashSet();
        var audit = await db.Set<iPath.Domain.Audit.AuditLogEntry>().AsNoTracking().Where(a => a.ObjectType == "Case" && a.ObjectId == caseId.ToString()).OrderBy(a => a.OccurredOn).ThenBy(a => a.Id).ToListAsync(ct);

        var questionnaireIds = responses.Select(r => r.QuestionnaireId).Concat(commentForms.Select(r => r.QuestionnaireId)).Distinct().ToList();
        var versionIds = responses.Select(r => r.VersionId).Concat(commentForms.Select(r => r.VersionId)).Distinct().ToList();
        var names = await db.Questionnaires.AsNoTracking().Where(q => questionnaireIds.Contains(q.Id)).ToDictionaryAsync(q => q.Id, q => q.Name, ct);
        var numbers = await db.QuestionnaireVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => (int?)v.Number, ct);

        var people = await PeopleAsync(
            db,
            [@case.OwnerId, .. comments.Select(c => c.AuthorId), .. tasks.SelectMany(t => new Guid?[] { t.AssigneeId, t.AssignerId, t.ClosedById }).OfType<Guid>()],
            ct);
        CaseJsonPerson? Person(Guid? id) => id is { } known ? people.GetValueOrDefault(known) ?? new CaseJsonPerson(known.ToString(), null, null) : null;

        var bodySite = @case.BodySiteCode is { } code
            ? new CaseJsonBodySite(code, BodySiteTitle(group, community, code),
                @case.BodySiteQualifiers.Select(q => new CaseJsonBodySiteQualifier(q.Axis, q.Code, q.System, QualifierTitle(group, community, q))).ToList())
            : null;

        return new CaseJsonDocument(
            CaseJson.SchemaVersion,
            caseId.ToString(),
            new CaseJsonRef(community.Id.ToString(), community.Name),
            new CaseJsonRef(group.Id.ToString(), group.Name),
            Person(@case.OwnerId),
            new CaseJsonCase(
                @case.State.ToString(),
                @case.Title,
                @case.Subtitle,
                @case.AccessionNo,
                @case.Description,
                @case.DescriptionFormat.ToString(),
                @case.LegacyDescriptionHtml,
                @case.CaseType,
                @case.LegacyType,
                bodySite,
                @case.CommentsHiddenUntilOwnComment,
                @case.LegacyAllowAdd,
                @case.LegacyId,
                CaseJson.Time(@case.EnteredOn),
                CaseJson.Time(@case.PublishedOn),
                CaseJson.Time(@case.TrashedOn),
                @case.RemovalReason,
                CaseJson.Time(@case.ImportedOn),
                CaseJson.Time(@case.CreatedOn),
                @case.CreatedBy,
                CaseJson.Time(@case.ModifiedOn),
                @case.ModifiedBy,
                @case.Version),
            [.. documents.OrderBy(d => d.ParentId).ThenBy(d => d.SortOrder).ThenBy(d => d.Id).Select(d => File(d, images.GetValueOrDefault(d.Id), driveNames))],
            [.. comments.Select(c => Comment(c, @case, now, Person(c.AuthorId), commentForms.Where(f => f.CommentId == c.Id).OrderBy(f => f.QuestionnaireId).ToList(), names, numbers))],
            [.. responses.OrderBy(r => r.QuestionnaireId).Select(r => ToResponse(r.QuestionnaireId, r.VersionId, r.CreatedOn, r.ModifiedOn, r.Json, names, numbers))],
            [.. tasks.Select(t => new CaseJsonTask(
                t.Id.ToString(), t.Type.ToString(), t.Mode.ToString(), t.State.ToString(), Person(t.AssigneeId), Person(t.AssignerId), t.Note, CaseJson.Time(t.DeadlineOn), t.Attempt,
                CaseJson.Time(t.CreatedOn), CaseJson.Time(t.AcceptedOn), CaseJson.Time(t.ClosedOn), Person(t.ClosedById), t.Reason))],
            [.. audit.Where(a => !CommentAction(a.Action) || (CommentIdOf(a.Payload) is { } of && published.Contains(of))).Select(a => new CaseJsonHistory(CaseJson.Time(a.OccurredOn), a.Action, a.UserId, Json(a.Payload)))]);
    }

    // The audit entries that name a comment (DomainEventMappings): of a comment that is not in the backup they say that it existed, so they are left out with it.
    private static bool CommentAction(string action) => action is "CommentPosted" or "CommentEdited" or "OpinionLocked" or "CommentRemoved";

    private static Guid? CommentIdOf(string? payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload ?? "{}");
            return document.RootElement.TryGetProperty("CommentId", out var id) && id.TryGetGuid(out var guid) ? guid : document.RootElement.TryGetProperty("commentId", out var camel) && camel.TryGetGuid(out var g2) ? g2 : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string? BodySiteTitle(iPath.Domain.Groups.Group group, iPath.Domain.Communities.Community community, string code)
    {
        var set = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        return valueSets.Titles(set, [code], "en")?.GetValueOrDefault(code);
    }

    private string? QualifierTitle(iPath.Domain.Groups.Group group, iPath.Domain.Communities.Community community, BodySiteQualifier qualifier) =>
        valueSets.QualifierTitle("en", qualifier.Axis, qualifier.Code, qualifier.System);

    private static CaseJsonFile File(CaseDocument d, CaseImage? image, Dictionary<string, string> driveNames) => new(
        d.Id.ToString(),
        d.ParentId?.ToString(),
        d.Kind.ToString(),
        d.SortOrder,
        image?.OriginalFileName,
        image?.ContentType,
        image?.Size,
        image?.ContentHash,
        image?.StorageProfileId,
        image?.ImportStatus?.ToString(),
        image is not null ? driveNames.GetValueOrDefault(image.BlobKey) : null,
        d.Metadata.Title,
        d.Metadata.Description,
        d.Metadata.Stain,
        d.Metadata.Magnification,
        d.Metadata.Url,
        d.Metadata.Host,
        d.LegacyId,
        CaseJson.Time(d.CreatedOn),
        CaseJson.Time(d.ModifiedOn));

    // hidden: iPath keeps the comment from ordinary readers at this moment (blind opinions: a comment of a blind case is shown to others only once it is
    // locked, and to a reader only once that reader has locked their own). An imported image's own comment is never hidden. The backup holds all of them.
    private CaseJsonComment Comment(Comment c, Case @case, DateTimeOffset now, CaseJsonPerson? author, List<CommentResponse> forms, Dictionary<Guid, string> names, Dictionary<Guid, int?> numbers)
    {
        var blind = @case.CommentsHiddenUntilOwnComment && !c.IsImportedImageComment;
        var counts = c.LockedAt != null || c.EditableUntil <= now;
        var reason = !blind ? null : counts ? "BlindOpinionUntilReaderLocks" : "BlindOpinionNotLocked";
        return new CaseJsonComment(
            c.Id.ToString(),
            c.DocumentId?.ToString(),
            author,
            c.Type.ToString(),
            c.Text,
            CaseJson.Time(c.PostedOn),
            CaseJson.Time(c.EditableUntil),
            CaseJson.Time(c.LockedAt),
            CaseJson.Time(c.RemovedOn),
            c.RemovedBy?.ToString(),
            c.MorphologyCode,
            c.View is null ? null : JsonSerializer.SerializeToElement(c.View, CaseJson.Options),
            blind,
            reason,
            c.LegacyType,
            c.LegacyStatus,
            c.LegacyId,
            CaseJson.Time(c.ImportedOn),
            CaseJson.Time(c.CreatedOn),
            CaseJson.Time(c.ModifiedOn),
            [.. forms.Select(f => ToResponse(f.QuestionnaireId, f.VersionId, f.CreatedOn, f.ModifiedOn, f.Json, names, numbers))]);
    }

    private static CaseJsonResponse ToResponse(Guid questionnaireId, Guid versionId, DateTimeOffset created, DateTimeOffset modified, string json, Dictionary<Guid, string> names, Dictionary<Guid, int?> numbers)
    {
        var element = Json(json);
        return new CaseJsonResponse(
            questionnaireId.ToString(), names.GetValueOrDefault(questionnaireId), versionId.ToString(), numbers.GetValueOrDefault(versionId), CaseJson.Time(created), CaseJson.Time(modified),
            element, element is null ? json : null);
    }

    private static JsonElement? Json(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<Dictionary<Guid, CaseJsonPerson>> PeopleAsync(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var accounts = await db.Users.AsNoTracking().Where(u => wanted.Contains(u.Id)).Select(u => new { u.Id, u.UserName }).ToListAsync(ct);
        var profiles = await db.UserProfiles.AsNoTracking().Where(p => wanted.Contains(p.Id)).Select(p => new { p.Id, p.Data.FirstName, p.Data.FamilyName }).ToDictionaryAsync(p => p.Id, ct);
        return accounts.ToDictionary(
            a => a.Id,
            a =>
            {
                var profile = profiles.GetValueOrDefault(a.Id);
                return new CaseJsonPerson(a.Id.ToString(), PersonNames.ShownUserName(a.UserName, profile?.FirstName, profile?.FamilyName), PersonNames.FullName(profile?.FirstName, profile?.FamilyName));
            });
    }
}
