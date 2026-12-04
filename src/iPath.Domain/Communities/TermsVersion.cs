using iPath.Domain.Common;

namespace iPath.Domain.Communities;

public static class TermsErrors
{
    public static readonly Error TextRequired =
        Error.Validation("Terms.TextRequired", nameof(TermsVersion.Text), "The terms text is required.");

    public static readonly Error TextLength = Error.Validation(
        "Terms.TextLength",
        nameof(TermsVersion.Text),
        $"The terms text must not be longer than {TermsVersion.TextMaxLength} characters.");

    // The versions a registration, an application or an acceptance names are not the current ones (or name terms that
    // do not exist): the UI shows the current terms again and sends their versions.
    public static readonly Error Outdated =
        Error.Conflict("Terms.Outdated", "The terms have changed. Read the current terms and accept them again.");
}

// One version of the terms of use: the general terms (CommunityId null) or a community's own terms on top. Every edit
// adds a version; a version is never changed or deleted. ScopeKey names the series ("general" or the community id), so
// one unique index on (ScopeKey, Version) holds on every provider, where a null CommunityId would not be unique.
public sealed class TermsVersion : AuditableEntity
{
    public const int TextMaxLength = 100_000;
    public const int ScopeKeyMaxLength = 32;
    public const string GeneralScope = "general";

    private TermsVersion(Guid id, Guid? communityId, int version, string text) : base(id)
    {
        CommunityId = communityId;
        ScopeKey = ScopeKeyOf(communityId);
        Version = version;
        Text = text;
    }

    public Guid? CommunityId { get; private set; }

    public string ScopeKey { get; private set; }

    public int Version { get; private set; }

    // Markdown, stored as typed; the UI renders it.
    public string Text { get; private set; }

    public static string ScopeKeyOf(Guid? communityId) => communityId?.ToString("N") ?? GeneralScope;

    public static Result<string, Error> ValidText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? TermsErrors.TextRequired
        : text.Length > TextMaxLength ? TermsErrors.TextLength
        : text;

    public static Result<TermsVersion, Error> Create(Guid id, Guid? communityId, int version, string? text, DateTimeOffset now)
    {
        var valid = ValidText(text);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var terms = new TermsVersion(id, communityId, version, valid.Value);
        terms.Raise(new TermsVersionCreated(id, communityId, version, now));
        return terms;
    }
}
