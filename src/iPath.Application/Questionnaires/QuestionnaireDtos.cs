using iPath.Application.Abstractions;
using iPath.Domain.Common;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// "Questionnaires:MaxUploadBytes": the size cap of one uploaded FHIR file (2 MB by default), checked while the upload is read.
public sealed record QuestionnaireLimits(long MaxBytes)
{
    public const string MaxBytesKey = "Questionnaires:MaxUploadBytes";
    public const long DefaultMaxBytes = 2 * 1024 * 1024;
}

public sealed record QuestionnaireVersionDto(
    int Number,
    QuestionnaireVersionStatus Status,
    int ItemCount,
    string? FileName,
    DateTimeOffset UploadedOn,
    Guid? UploadedBy,
    string? UploadedByName);

public sealed record QuestionnaireDto(
    Guid Id,
    string FhirId,
    string Name,
    QuestionnaireUsage Usage,
    IReadOnlyList<QuestionnaireUsage> AlsoUsages,
    IReadOnlyList<string> BodySites,
    QuestionnaireTextMode TextMode,
    IReadOnlyList<QuestionnaireTextTemplate> Templates,
    bool Active,
    int Revision,
    int SortOrder,
    DateTimeOffset CreatedOn,
    DateTimeOffset ModifiedOn,
    Guid? ModifiedBy,
    string? ModifiedByName,
    QuestionnaireVersionDto CurrentVersion)
{
    // QL1: who links it, and per usage how many communities and groups do.
    public IReadOnlyList<QuestionnaireUsedByDto> UsedBy { get; init; } = [];

    public IReadOnlyList<QuestionnaireUsageCountDto> UsageCounts { get; init; } = [];
}

// The answers of the writes carry only what the write itself decided; the detail call has the stamped audit fields.
public sealed record QuestionnaireCreatedDto(Guid Id, string FhirId, string Name, int ItemCount);

public sealed record QuestionnaireVersionAddedDto(int Number, int ItemCount, bool IdRewritten);

public sealed record QuestionnaireSettingsDto(
    string Name,
    QuestionnaireUsage Usage,
    IReadOnlyList<QuestionnaireUsage> AlsoUsages,
    IReadOnlyList<string> BodySites,
    QuestionnaireTextMode TextMode,
    IReadOnlyList<QuestionnaireTextTemplate> Templates,
    bool Active,
    int Revision,
    int SortOrder)
{
    public static QuestionnaireSettingsDto Of(Questionnaire q) =>
        new(q.Name, q.Usage, q.AlsoUsages, q.Settings.BodySites, q.Settings.TextMode, q.Settings.Templates, q.Active, q.Revision, q.SortOrder);
}

public sealed record QuestionnaireFileDto(string FileName, byte[] Content);

internal static class QuestionnaireDtos
{
    public static async Task<Result<QuestionnaireDto, Error>> LoadAsync(IAppDbContext db, Guid id, CancellationToken ct)
    {
        var questionnaire = await db.Questionnaires.AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct);
        if (questionnaire is null)
        {
            return QuestionnaireErrors.NotFound;
        }

        var current = await db.QuestionnaireVersions.AsNoTracking()
            .SingleAsync(v => v.QuestionnaireId == id && v.Number == questionnaire.CurrentVersionNumber, ct);
        var names = await NamesAsync(db, [current.CreatedBy, questionnaire.ModifiedBy], ct);
        var usedBy = (await QuestionnaireUsedBy.ForAsync(db, [id], ct)).GetValueOrDefault(id) ?? [];
        return ToDto(questionnaire, current, names) with { UsedBy = usedBy, UsageCounts = QuestionnaireUsedBy.Counts(usedBy) };
    }

    public static QuestionnaireDto ToDto(Questionnaire q, QuestionnaireVersion current, IReadOnlyDictionary<Guid, string> names) => new(
        q.Id,
        q.FhirId,
        q.Name,
        q.Usage,
        q.AlsoUsages,
        q.Settings.BodySites,
        q.Settings.TextMode,
        q.Settings.Templates,
        q.Active,
        q.Revision,
        q.SortOrder,
        q.CreatedOn,
        q.ModifiedOn,
        ActorOf(q.ModifiedBy),
        NameOf(q.ModifiedBy, names),
        ToDto(current, names));

    public static QuestionnaireVersionDto ToDto(QuestionnaireVersion v, IReadOnlyDictionary<Guid, string> names) => new(
        v.Number,
        v.Status,
        v.ItemCount,
        v.FileName,
        v.CreatedOn,
        ActorOf(v.CreatedBy),
        NameOf(v.CreatedBy, names));

    public static async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IAppDbContext db, IEnumerable<string> actors, CancellationToken ct)
    {
        var ids = actors.Select(ActorOf).OfType<Guid>().Distinct().ToList();
        var profiles = await db.UserProfiles.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, First = p.Data.FirstName, Family = p.Data.FamilyName })
            .ToListAsync(ct);
        var names = profiles
            .Select(p => (p.Id, Name: string.Join(" ", new[] { p.First, p.Family }.Where(n => !string.IsNullOrWhiteSpace(n)))))
            .Where(p => p.Name.Length > 0)
            .ToDictionary(p => p.Id, p => p.Name);
        var unnamed = ids.Where(id => !names.ContainsKey(id)).ToList();
        var userNames = await db.UserNames.Where(u => unnamed.Contains(u.Id)).ToListAsync(ct);
        foreach (var user in userNames.Where(u => !string.IsNullOrEmpty(u.UserName)))
        {
            names[user.Id] = user.UserName!;
        }

        return names;
    }

    private static Guid? ActorOf(string actor) => Guid.TryParse(actor, out var id) ? id : null;

    private static string? NameOf(string actor, IReadOnlyDictionary<Guid, string> names) =>
        ActorOf(actor) is { } id && names.TryGetValue(id, out var name) ? name : null;
}
