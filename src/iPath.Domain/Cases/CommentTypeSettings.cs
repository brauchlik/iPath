using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// K1a: whether a case-level comment type is switched on. The community and the group each keep three nullable flags in
// their settings JSON (a row written before K1a has none: it reads as unset); a group value wins, then the community's,
// then the default. Note is on an image, always allowed, not configurable.
public static class CommentTypeSettings
{
    public static readonly CommentType[] Configurable = [CommentType.Comment, CommentType.FinalAssessment, CommentType.FollowUp];

    public static bool IsConfigurable(CommentType type) => type != CommentType.Note && Enum.IsDefined(type);

    // K1b: the questionnaire usage whose forms a type offers; a Note has none.
    public static Questionnaires.QuestionnaireUsage? Usage(CommentType type) => type switch
    {
        CommentType.Comment => Questionnaires.QuestionnaireUsage.Annotation,
        CommentType.FinalAssessment => Questionnaires.QuestionnaireUsage.FinalAssessment,
        CommentType.FollowUp => Questionnaires.QuestionnaireUsage.FollowUp,
        _ => null,
    };

    public static bool Default(CommentType type) => type == CommentType.Comment;

    public static bool Active(CommentType type, bool? group, bool? community) =>
        type == CommentType.Note || (group ?? community ?? Default(type));

    // K1c: whether the morphology field is on for a type: the group's own toggle, else the community's, else off; a Note never has one.
    public static bool MorphologyOn(CommentType type, bool? group, bool? community) =>
        type != CommentType.Note && (group ?? community ?? false);

    // K1c: the request's map (type name to inherit, on or off) checked as a whole before anything is applied; a type left out is untouched.
    public static Result<List<(CommentType Type, bool? On)>, Error> ParseMorphologyField(IReadOnlyDictionary<string, string?>? map)
    {
        var parsed = new List<(CommentType Type, bool? On)>();
        var seen = new HashSet<CommentType>();
        foreach (var (name, value) in map ?? new Dictionary<string, string?>())
        {
            var type = Parse(name);
            if (type.IsFailure)
            {
                return type.Error;
            }

            if (!IsConfigurable(type.Value) || !seen.Add(type.Value) || value is not ("inherit" or "on" or "off"))
            {
                return CaseErrors.CommentUnknownType;
            }

            parsed.Add((type.Value, value == "inherit" ? null : value == "on"));
        }

        return parsed;
    }

    public static Result<CommentType, Error> Parse(string? type)
    {
        foreach (var candidate in Enum.GetValues<CommentType>())
        {
            if (string.Equals(candidate.ToString(), type?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return CaseErrors.CommentUnknownType;
    }
}
