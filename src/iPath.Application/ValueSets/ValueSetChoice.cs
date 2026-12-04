using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Application.ValueSets;

// K1c: what a community or group has chosen (null = unset: a group inherits the community, the community the system default) and what counts.
public sealed record ValueSetChoiceDto(string? Morphology, string? Topography, string EffectiveMorphology, string EffectiveTopography)
{
    public static ValueSetChoiceDto Of(Community community) => new(
        community.ValueSetOf(ValueSetKind.Morphology),
        community.ValueSetOf(ValueSetKind.Topography),
        ValueSetIds.Effective(ValueSetKind.Morphology, null, community.ValueSetOf(ValueSetKind.Morphology)),
        ValueSetIds.Effective(ValueSetKind.Topography, null, community.ValueSetOf(ValueSetKind.Topography)));

    public static ValueSetChoiceDto Of(Group group, Community community) => new(
        group.ValueSetOf(ValueSetKind.Morphology),
        group.ValueSetOf(ValueSetKind.Topography),
        Effective(ValueSetKind.Morphology, group, community),
        Effective(ValueSetKind.Topography, group, community));

    public static string Effective(ValueSetKind kind, Group group, Community community) =>
        ValueSetIds.Effective(kind, group.ValueSetOf(kind), community.ValueSetOf(kind));
}

// A request's value set id: null leaves the setting, "" returns it to inherit (group) or the default (community), an id must be one the
// catalog holds, of the right kind. Only a change is checked, so a set whose file is gone later does not lock the other settings.
public static class ValueSetChoice
{
    public static Result<(bool Touched, string? Id), Error> Check(IValueSetCatalog catalog, ValueSetKind kind, string? requested, string? current)
    {
        if (requested is null)
        {
            return (false, null);
        }

        var parsed = ValueSetErrors.Parse(requested);
        if (parsed.IsFailure)
        {
            return parsed.Error;
        }

        var id = parsed.Value;
        if (string.IsNullOrEmpty(id))
        {
            return (true, null);
        }

        return id == current || catalog.KindOf(id) == kind ? (true, id) : ValueSetErrors.Unknown;
    }
}
