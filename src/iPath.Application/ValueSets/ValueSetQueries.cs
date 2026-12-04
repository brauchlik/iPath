using System.Text.RegularExpressions;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;

namespace iPath.Application.ValueSets;

public static class ValueSetQueryLimits
{
    public const int MaxTake = 50;
    public const int DefaultTake = 25;
    public const int MaxQueryLength = 64;
    public const int MaxTitleCodes = 50;
}

// K1c (rule table V in the K1c report (project archive)): reads of the loaded value sets, reference data for the pickers. Any signed-in user (the
// authorizer's UseContent check); no case data, nothing per user. Absent language: English. The folder is the server's configuration: no
// request value reaches the file system (an id is only ever a dictionary key).
public sealed record ListValueSets(string? Lang) : IQuery<Result<IReadOnlyList<ValueSetInfo>, Error>>;

public sealed record SearchValueSet(string Id, string? Q, string? Parent, string? Lang, int? Skip, int? Take) : IQuery<Result<ValueSetPage, Error>>;

public sealed record GetValueSetTitles(string Id, string? Codes, string? Lang) : IQuery<Result<IReadOnlyDictionary<string, string>, Error>>;

// VS1: the Admin > System > Value sets section names the setting and the folder name (last path segment only) next to the loaded sets.
public sealed record ValueSetFolderDto(string Setting, string? FolderName);

public sealed record GetValueSetFolder : IQuery<Result<ValueSetFolderDto, Error>>;

public static partial class ValueSetQueryChecks
{
    public static string? Language(string? lang) => lang is null ? "en" : LanguagePattern().IsMatch(lang) ? lang : null;

    [GeneratedRegex("^[a-z]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();
}

public static class ListValueSetsHandler
{
    public static async Task<Result<IReadOnlyList<ValueSetInfo>, Error>> Handle(ListValueSets query, IAuthorizer authorizer, IValueSetCatalog catalog, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return ValueSetQueryChecks.Language(query.Lang) is { } language
            ? Result<IReadOnlyList<ValueSetInfo>, Error>.Success(catalog.List(language))
            : ValueSetErrors.BadLanguage;
    }
}

public static class SearchValueSetHandler
{
    public static async Task<Result<ValueSetPage, Error>> Handle(SearchValueSet query, IAuthorizer authorizer, IValueSetCatalog catalog, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (ValueSetQueryChecks.Language(query.Lang) is not { } language)
        {
            return ValueSetErrors.BadLanguage;
        }

        if ((query.Q?.Length ?? 0) > ValueSetQueryLimits.MaxQueryLength || (query.Parent?.Length ?? 0) > ValueSetQueryLimits.MaxQueryLength
            || query.Skip is < 0 || query.Take is < 1 or > ValueSetQueryLimits.MaxTake)
        {
            return ValueSetErrors.BadQuery;
        }

        return catalog.Search(query.Id, query.Q, query.Parent, language, query.Skip ?? 0, query.Take ?? ValueSetQueryLimits.DefaultTake) is { } page
            ? page
            : ValueSetErrors.NotFound;
    }
}

public static class GetValueSetTitlesHandler
{
    public static async Task<Result<IReadOnlyDictionary<string, string>, Error>> Handle(GetValueSetTitles query, IAuthorizer authorizer, IValueSetCatalog catalog, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (ValueSetQueryChecks.Language(query.Lang) is not { } language)
        {
            return ValueSetErrors.BadLanguage;
        }

        var wanted = (query.Codes ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (wanted.Length > ValueSetQueryLimits.MaxTitleCodes || wanted.Any(c => c.Length > ValueSetQueryLimits.MaxQueryLength))
        {
            return ValueSetErrors.BadQuery;
        }

        return catalog.Titles(query.Id, wanted, language) is { } titles
            ? Result<IReadOnlyDictionary<string, string>, Error>.Success(titles)
            : ValueSetErrors.NotFound;
    }
}

public static class GetValueSetFolderHandler
{
    public const string Setting = "ValueSets:Folder";

    public static async Task<Result<ValueSetFolderDto, Error>> Handle(GetValueSetFolder query, IAuthorizer authorizer, IValueSetCatalog catalog, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewValueSetStatus, null, ct);
        return actor.IsFailure ? actor.Error : new ValueSetFolderDto(Setting, catalog.FolderName);
    }
}
