using iPath.Application.Abstractions;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// QL1: what the link editor shows. Questionnaire facts (name, active, versions, body sites) come with each link so the page needs no
// second call; Choices are the active questionnaires offered for the usage (main or additional) the owner can still add (the admin list is for system admins only).
public sealed record QuestionnaireLinkDto(
    Guid QuestionnaireId,
    string Name,
    bool Active,
    int CurrentVersion,
    IReadOnlyList<string> BodySites,
    IReadOnlyList<string>? BodySiteFilter);

public sealed record QuestionnaireChoiceDto(Guid Id, string Name, int CurrentVersion, IReadOnlyList<string> BodySites);

// Inherits and InheritedLinks are set for a group only: Inherits is true while the group has no links of its own for the usage, and
// InheritedLinks are the community's, read only.
public sealed record UsageLinksDto(
    QuestionnaireUsage Usage,
    IReadOnlyList<QuestionnaireLinkDto> Links,
    bool? Inherits,
    IReadOnlyList<QuestionnaireLinkDto>? InheritedLinks,
    IReadOnlyList<QuestionnaireChoiceDto> Choices);

public sealed record QuestionnaireLinksDto(int Version, IReadOnlyList<UsageLinksDto> Usages);

public sealed record QuestionnaireLinkInput(Guid QuestionnaireId, IReadOnlyList<string>? BodySiteFilter);

internal static class QuestionnaireLinkViews
{
    // replaced: the usage a write is about to store, so the answer shows the new list although the rows are saved after the handler.
    public static async Task<QuestionnaireLinksDto> OfCommunityAsync(
        IAppDbContext db,
        Guid communityId,
        int version,
        (QuestionnaireUsage Usage, IReadOnlyList<CheckedLink> Links)? replaced,
        CancellationToken ct)
    {
        var rows = await db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == communityId).ToListAsync(ct);
        var own = rows.Select(l => new Row(l.QuestionnaireId, l.Usage, l.Priority, l.BodySiteFilter)).ToList();
        Replace(own, replaced);
        return await BuildAsync(db, version, own, null, ct);
    }

    public static async Task<QuestionnaireLinksDto> OfGroupAsync(
        IAppDbContext db,
        Group group,
        (QuestionnaireUsage Usage, IReadOnlyList<CheckedLink> Links)? replaced,
        CancellationToken ct)
    {
        var groupRows = await db.GroupQuestionnaireLinks.AsNoTracking().Where(l => l.GroupId == group.Id).ToListAsync(ct);
        var communityRows = await db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == group.CommunityId).ToListAsync(ct);
        return await BuildAsync(
            db,
            group.Version,
            Replace(groupRows.Select(l => new Row(l.QuestionnaireId, l.Usage, l.Priority, null)).ToList(), replaced),
            communityRows.Select(l => new Row(l.QuestionnaireId, l.Usage, l.Priority, l.BodySiteFilter)).ToList(),
            ct);
    }

    private static List<Row> Replace(List<Row> rows, (QuestionnaireUsage Usage, IReadOnlyList<CheckedLink> Links)? replaced)
    {
        if (replaced is { } r)
        {
            rows.RemoveAll(x => x.Usage == r.Usage);
            rows.AddRange(r.Links.Select(l => new Row(l.QuestionnaireId, r.Usage, l.Priority, l.BodySiteFilter)));
        }

        return rows;
    }

    private static async Task<QuestionnaireLinksDto> BuildAsync(IAppDbContext db, int version, List<Row> own, List<Row>? inherited, CancellationToken ct)
    {
        var ids = own.Concat(inherited ?? []).Select(r => r.QuestionnaireId).Distinct().ToList();
        var linked = await db.Questionnaires.AsNoTracking().Where(q => ids.Contains(q.Id)).ToDictionaryAsync(q => q.Id, ct);
        var active = await db.Questionnaires.AsNoTracking().Where(q => q.Active).ToListAsync(ct);

        var usages = Enum.GetValues<QuestionnaireUsage>().Select(usage =>
        {
            var links = Dtos(own, usage, linked);
            return new UsageLinksDto(
                usage,
                links,
                inherited is null ? null : links.Count == 0,
                inherited is null ? null : Dtos(inherited, usage, linked),
                active
                    .Where(q => q.OffersFor(usage))
                    .OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(q => q.Id)
                    .Select(q => new QuestionnaireChoiceDto(q.Id, q.Name, q.CurrentVersionNumber, q.Settings.BodySites))
                    .ToList());
        }).ToList();
        return new QuestionnaireLinksDto(version, usages);
    }

    private static List<QuestionnaireLinkDto> Dtos(IEnumerable<Row> rows, QuestionnaireUsage usage, IReadOnlyDictionary<Guid, Questionnaire> linked) =>
        rows
            .Where(r => r.Usage == usage && linked.ContainsKey(r.QuestionnaireId))
            .OrderBy(r => r.Priority)
            .ThenBy(r => linked[r.QuestionnaireId].Name, StringComparer.OrdinalIgnoreCase)
            .Select(r =>
            {
                var q = linked[r.QuestionnaireId];
                return new QuestionnaireLinkDto(q.Id, q.Name, q.Active, q.CurrentVersionNumber, q.Settings.BodySites, r.BodySiteFilter);
            })
            .ToList();

    private sealed record Row(Guid QuestionnaireId, QuestionnaireUsage Usage, int Priority, string[]? BodySiteFilter);
}
