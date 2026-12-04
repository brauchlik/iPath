using System.Text.RegularExpressions;

namespace iPath.Application.ApiTokens;

public sealed record ApiScopeInfo(string Name, bool IsReadOnly);

// The catalog of API token scopes (TOKEN1), the one place that names them. A scope is "<area>:<action>", the action is read or write, and
// write does not imply read: each endpoint declares exactly one scope. Adding a scope is a constant, a line in All, the endpoints marked
// with AllowedForTokens, the committed list in the tests and the UI text (the API tokens design note (project archive) section 2).
public static partial class ApiScopes
{
    public const string QuestionnairesRead = "questionnaires:read";
    public const string QuestionnairesWrite = "questionnaires:write";
    public const string CommunityQuestionnairesRead = "community-questionnaires:read";
    public const string CommunityQuestionnairesWrite = "community-questionnaires:write";
    public const string CommunityValueSetsRead = "community-value-sets:read";
    public const string CommunityValueSetsWrite = "community-value-sets:write";
    public const string CasesRead = "cases:read";
    public const string CasesWrite = "cases:write";
    public const string CommentsWrite = "comments:write";

    public static readonly IReadOnlyList<ApiScopeInfo> All =
    [
        new(QuestionnairesRead, true),
        new(QuestionnairesWrite, false),
        new(CommunityQuestionnairesRead, true),
        new(CommunityQuestionnairesWrite, false),
        new(CommunityValueSetsRead, true),
        new(CommunityValueSetsWrite, false),
        new(CasesRead, true),
        new(CasesWrite, false),
        new(CommentsWrite, false),
    ];

    public static bool IsKnown(string? name) => name is not null && All.Any(s => s.Name == name);

    [GeneratedRegex("^[a-z][a-z0-9-]*:(read|write)$")]
    public static partial Regex Format();
}
