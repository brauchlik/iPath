using iPath.Application.Abstractions;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

public enum LinkOwnerKind
{
    Community,
    Group,
}

// CommunityId: the community itself, or the group's home community (the admin page of a group sits under it).
public sealed record QuestionnaireUsedByDto(LinkOwnerKind Kind, Guid Id, string Name, QuestionnaireUsage Usage, Guid CommunityId);

public sealed record QuestionnaireUsageCountDto(QuestionnaireUsage Usage, int Communities, int Groups);

// QL1: who links a questionnaire. Two grouped queries for any number of questionnaires, never one per row.
internal static class QuestionnaireUsedBy
{
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<QuestionnaireUsedByDto>>> ForAsync(IAppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var communities = await db.CommunityQuestionnaireLinks.AsNoTracking()
            .Where(l => ids.Contains(l.QuestionnaireId))
            .Join(db.Communities, l => l.CommunityId, c => c.Id, (l, c) => new { l.QuestionnaireId, c.Id, c.Name, l.Usage })
            .ToListAsync(ct);
        var groups = await db.GroupQuestionnaireLinks.AsNoTracking()
            .Where(l => ids.Contains(l.QuestionnaireId))
            .Join(db.Groups, l => l.GroupId, g => g.Id, (l, g) => new { l.QuestionnaireId, g.Id, g.Name, g.CommunityId, l.Usage })
            .ToListAsync(ct);
        return communities
            .Select(c => (c.QuestionnaireId, Dto: new QuestionnaireUsedByDto(LinkOwnerKind.Community, c.Id, c.Name, c.Usage, c.Id)))
            .Concat(groups.Select(g => (g.QuestionnaireId, Dto: new QuestionnaireUsedByDto(LinkOwnerKind.Group, g.Id, g.Name, g.Usage, g.CommunityId))))
            .GroupBy(x => x.QuestionnaireId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<QuestionnaireUsedByDto>)g.Select(x => x.Dto).OrderBy(d => d.Kind).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static IReadOnlyList<QuestionnaireUsageCountDto> Counts(IReadOnlyList<QuestionnaireUsedByDto> usedBy) =>
        Enum.GetValues<QuestionnaireUsage>()
            .Select(usage => new QuestionnaireUsageCountDto(
                usage,
                usedBy.Count(u => u.Usage == usage && u.Kind == LinkOwnerKind.Community),
                usedBy.Count(u => u.Usage == usage && u.Kind == LinkOwnerKind.Group)))
            .ToList();
}
