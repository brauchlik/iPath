using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using iPath.Domain.Accounts;
using iPath.Domain.Common;

namespace iPath.Infrastructure.LegacyImport;

// What one legacy row becomes: an account (User) or nothing (SkipReason), plus whatever was odd about it. Source and
// Target are the row's line in the mapping table of the report.
public sealed record LegacyMapping(
    int LegacyId,
    string Source,
    string Target,
    LegacyAccount? Account,
    string? SkipReason,
    IReadOnlyList<LegacyProblem> Problems);

public sealed record LegacyAccount(
    int LegacyId,
    string UserName,
    string Email,
    bool EmailConfirmed,
    AccountStatus Status,
    string? BanReason,
    string? PasswordMd5,
    ProfileValues Profile,
    int? LegacyStatus,
    int? LegacyDeleted);

// Field is a column or profile field name and Kind a fixed code: a problem never carries a value of the row.
public sealed record LegacyProblem(int LegacyId, string Field, string Kind);

public static class LegacySkipReasons
{
    public const string Deleted = "Deleted";
    public const string InvalidEmail = "InvalidEmail";
    public const string MissingUserName = "MissingUserName";
    public const string UserNameTooLong = "UserNameTooLong";

    // I1 fix round (the maintainer): in no group (group 1 counts) and the sender of no object or annotation.
    public const string NoAccessNoContent = "NoAccessNoContent";

    // SINCE1: a partial test import (--since) leaves out the person; an account imported earlier stays as it is.
    public const string OutsideSince = "OutsideSince";

    // The maintainer's rule for clashes (case-insensitive): the oldest row (lowest legacy id) wins, the others are skipped.
    public const string DuplicateEmail = "DuplicateEmail";
    public const string DuplicateUserName = "DuplicateUserName";

    // The address or user name belongs to an account in iPath that the run keeps (not imported, or taken over).
    public const string EmailOfAnotherAccount = "EmailOfAnotherAccount";
    public const string UserNameOfAnotherAccount = "UserNameOfAnotherAccount";
}

public static class LegacyProblemKinds
{
    // The stored bytes are not double-encoded UTF-8 (stored in another way); the stored text is used as it is.
    public const string NotDoubleEncoded = "NotDoubleEncoded";

    // MySQL's SQL decoding and a strict UTF-8 decoding of the same bytes disagree; the strict one is used.
    public const string DecodingDiffers = "DecodingDiffers";

    // A '?' or U+FFFD in a name: possibly a character lost before or during the legacy storage.
    public const string SuspiciousCharacter = "SuspiciousCharacter";

    public const string NotXml = "NotXml";

    // The deny-access flag held something other than empty, "0" or "1": treated as denied (fails closed).
    public const string UnexpectedDenyValue = "UnexpectedDenyValue";
    public const string Truncated = "Truncated";

    // A legacy subtitle held line breaks; the one-line subtitle has them as single spaces.
    public const string LineBreaksCollapsed = "LineBreaksCollapsed";
    public const string UnknownStatusBits = "UnknownStatusBits";

    // No unsalted MD5 hex: the account is imported without a legacy password (reset or Google only).
    public const string PasswordNotMd5 = "PasswordNotMd5";

    // Kept as it is, but a new account could not choose it (length or characters).
    public const string UserNameOutsideTodaysRules = "UserNameOutsideTodaysRules";

    // Imported, but the user name equals another account's email: sign-in by that name reaches the email's account, so
    // this one signs in by its own email only (A7 collision rule).
    public const string UserNameIsAnotherEmail = "UserNameIsAnotherEmail";

    // A member of legacy group 1 whose account is banned or disabled: not given the Admin role.
    public const string AdminNotGranted = "AdminNotGranted";
}

// The mapping of a legacy person row (see the A4 report for the table and the maintainer's later review). Status bits
// (user.module.php): 1 not confirmed, 2 inactive, 4 language editor, 8 guest; 128 marks an account the ipath07
// migration inactivated (ipath07_to_ipath2.php) and is informational only.
public static partial class LegacyUserMapping
{
    public const int NotConfirmed = 1;
    public const int Inactive = 2;
    public const int LanguageEditor = 4;
    public const int Guest = 8;
    public const int InactivatedByMigration = 128;
    private const int KnownBits = NotConfirmed | Inactive | LanguageEditor | Guest | InactivatedByMigration;

    // Identity's column sizes.
    private const int MaxNameLength = 256;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // ToUtc: the legacy server's local time to UTC (the registration date); null leaves the date out.
    public static LegacyMapping Map(LegacyPerson person, Func<DateTime?, DateTimeOffset?>? toUtc = null)
    {
        var problems = new List<LegacyProblem>();
        var email = Nfc(Decode(person.Id, "email", person.Email, problems)?.Trim());
        var userName = Nfc(Decode(person.Id, "username", person.UserName, problems)?.Trim());
        var data = Elements(person.Id, "data", Decode(person.Id, "data", person.Data, problems), problems);
        var info = Elements(person.Id, "info", Decode(person.Id, "info", person.Info, problems), problems);

        var status = person.Status ?? 0;
        if ((status & ~KnownBits) != 0)
        {
            problems.Add(new LegacyProblem(person.Id, "status", LegacyProblemKinds.UnknownStatusBits));
        }

        var denyValue = info.GetValueOrDefault("denyaccess");
        var deny = denyValue is { Length: > 0 } and not "0";
        if (deny && denyValue is not null && denyValue != "1")
        {
            problems.Add(new LegacyProblem(person.Id, "denyaccess", LegacyProblemKinds.UnexpectedDenyValue));
        }

        var deleted = person.Deleted is not null and not 0;
        var source = $"status {status}{(deny ? " + deny access" : string.Empty)}{(deleted ? " + deleted" : string.Empty)}";

        var skip = deleted ? LegacySkipReasons.Deleted
            : email is not { Length: <= MaxNameLength } || !EmailAddress.IsValid(email) ? LegacySkipReasons.InvalidEmail
            : string.IsNullOrEmpty(userName) ? LegacySkipReasons.MissingUserName
            : userName.Length > MaxNameLength ? LegacySkipReasons.UserNameTooLong
            : null;
        if (skip is not null)
        {
            return new LegacyMapping(person.Id, source, $"skipped ({skip})", null, skip, problems);
        }

        if (AccountRules.ValidUserName(userName).IsFailure)
        {
            problems.Add(new LegacyProblem(person.Id, "username", LegacyProblemKinds.UserNameOutsideTodaysRules));
        }

        Suspicious(person.Id, "username", userName, problems);
        var accountStatus = deny ? AccountStatus.Banned : (status & Inactive) != 0 ? AccountStatus.Disabled : AccountStatus.Active;
        var confirmed = (status & NotConfirmed) == 0;
        var banReason = deny ? Limit(person.Id, "denyreason", info.GetValueOrDefault("denyreason"), Application.Accounts.User.BanReasonMaxLength, problems) : null;
        // MySQL's PAD SPACE comparison let the PHP login match a digest with trailing spaces in the column, so they are
        // dropped here too; anything else around the digest never matched there and is no password here either.
        var md5 = person.Password?.TrimEnd(' ') is { } password && Md5Pattern().IsMatch(password) ? password.ToLowerInvariant() : null;
        if (md5 is null)
        {
            problems.Add(new LegacyProblem(person.Id, "password", LegacyProblemKinds.PasswordNotMd5));
        }

        var account = new LegacyAccount(
            person.Id,
            userName!,
            email!,
            confirmed,
            accountStatus,
            banReason,
            md5,
            Profile(person.Id, userName!, data, problems, toUtc?.Invoke(person.Entered)),
            person.Status,
            person.Deleted);
        var target = $"{accountStatus}, email {(confirmed ? "confirmed" : "unconfirmed")}";
        return new LegacyMapping(person.Id, source, target, account, null, problems);
    }

    // A person with neither access nor content is skipped (I1 fix round); one skipped for another reason stays as it is.
    public static LegacyMapping WithoutAccessOrContent(LegacyMapping mapping, HashSet<int> withAccessOrContent) =>
        mapping.Account is null || withAccessOrContent.Contains(mapping.LegacyId)
            ? mapping
            : mapping with
            {
                Target = $"skipped ({LegacySkipReasons.NoAccessNoContent})",
                Account = null,
                SkipReason = LegacySkipReasons.NoAccessNoContent,
            };

    public static LegacyMapping OutsideSince(LegacyMapping mapping, IReadOnlySet<int> sinceUsers) =>
        mapping.Account is null || sinceUsers.Contains(mapping.LegacyId)
            ? mapping
            : mapping with
            {
                Target = $"skipped ({LegacySkipReasons.OutsideSince})",
                Account = null,
                SkipReason = LegacySkipReasons.OutsideSince,
            };

    private static ProfileValues Profile(int legacyId, string userName, Dictionary<string, string> data, List<LegacyProblem> problems, DateTimeOffset? registeredOn)
    {
        string? Field(ProfileField field, params string[] elements)
        {
            var value = elements.Select(e => data.GetValueOrDefault(e)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            return Limit(legacyId, field.ToString(), value, UserProfile.MaxLengths[field], problems);
        }

        var firstName = Nfc(Field(ProfileField.FirstName, "firstname"));
        var familyName = Nfc(Field(ProfileField.FamilyName, "name"));
        Suspicious(legacyId, nameof(ProfileField.FirstName), firstName, problems);
        Suspicious(legacyId, nameof(ProfileField.FamilyName), familyName, problems);
        return new ProfileValues(
            firstName,
            familyName,
            Limit(legacyId, nameof(ProfileField.Initials), Initials(firstName, familyName, userName), UserProfile.MaxLengths[ProfileField.Initials], problems),
            Field(ProfileField.Specialisation, "specialisation"),
            Field(ProfileField.Organisation, "institute"),
            Field(ProfileField.Phone, "phone", "mobilephone"),
            Field(ProfileField.Street, "street"),
            Field(ProfileField.PostalCode, "zip"),
            Field(ProfileField.City, "city"),
            Field(ProfileField.Country, "country"),
            Field(ProfileField.Title, "title"),
            Extras: new ProfileExtras(
                Field(ProfileField.Subspecialisation, "subspecialisation"),
                Field(ProfileField.Qualification, "qualification"),
                Field(ProfileField.Position, "position"),
                registeredOn));
    }

    // As iPath.NET's SyncImport made them: first letters of first and family name, else the first letter of the user name.
    internal static string Initials(string? firstName, string? familyName, string userName)
    {
        static string First(string value) => new System.Globalization.StringInfo(value).SubstringByTextElements(0, 1);
        return !string.IsNullOrEmpty(firstName)
            ? First(firstName) + (string.IsNullOrEmpty(familyName) ? string.Empty : First(familyName))
            : userName.Length > 0 ? First(userName) : "?";
    }

    internal static string? Decode(int legacyId, string column, LegacyText text, List<LegacyProblem> problems)
    {
        if (text.Bytes is null)
        {
            return text.Decoded;
        }

        // A character that latin1 cannot hold became '?' on the way back: the row was stored as real UTF-8 text.
        if (text.Bytes.Count(b => b == (byte)'?') > (text.Stored?.Count(c => c == '?') ?? 0))
        {
            problems.Add(new LegacyProblem(legacyId, column, LegacyProblemKinds.NotDoubleEncoded));
            return text.Stored;
        }

        string strict;
        try
        {
            strict = StrictUtf8.GetString(text.Bytes);
        }
        catch (DecoderFallbackException)
        {
            problems.Add(new LegacyProblem(legacyId, column, LegacyProblemKinds.NotDoubleEncoded));
            return text.Stored;
        }

        if (strict != text.Decoded)
        {
            problems.Add(new LegacyProblem(legacyId, column, LegacyProblemKinds.DecodingDiffers));
        }

        return strict;
    }

    // The legacy data and info columns are small XML documents of flat elements. A regular expression, not an XML
    // parser: the legacy code wrote them by string concatenation, with HTML entities and unescaped ampersands.
    private static Dictionary<string, string> Elements(int legacyId, string root, string? xml, List<LegacyProblem> problems)
    {
        var elements = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return elements;
        }

        if (!xml.TrimStart().StartsWith($"<{root}", StringComparison.Ordinal))
        {
            problems.Add(new LegacyProblem(legacyId, root, LegacyProblemKinds.NotXml));
            return elements;
        }

        // The children of the root element; the root itself would otherwise match as one element.
        var content = xml[(xml.IndexOf('>', StringComparison.Ordinal) + 1)..];
        foreach (Match match in ElementPattern().Matches(content))
        {
            elements.TryAdd(match.Groups["name"].Value, WebUtility.HtmlDecode(match.Groups["value"].Value).Trim());
        }

        return elements;
    }

    private static string? Limit(int legacyId, string field, string? value, int maxLength, List<LegacyProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        problems.Add(new LegacyProblem(legacyId, field, LegacyProblemKinds.Truncated));
        return TextLimit.Cut(trimmed, maxLength).TrimEnd();
    }

    private static void Suspicious(int legacyId, string field, string? value, List<LegacyProblem> problems)
    {
        if (value is not null && (value.Contains('?', StringComparison.Ordinal) || value.Contains('�', StringComparison.Ordinal)))
        {
            problems.Add(new LegacyProblem(legacyId, field, LegacyProblemKinds.SuspiciousCharacter));
        }
    }

    // Composed form, so "ü" typed as one character and as "u" plus a combining mark are the same name or address.
    private static string? Nfc(string? value) => value?.Normalize(NormalizationForm.FormC);

    [GeneratedRegex("^[0-9a-fA-F]{32}$")]
    private static partial Regex Md5Pattern();

    [GeneratedRegex(@"<(?<name>[A-Za-z_][\w\-]*)>(?<value>.*?)</\k<name>>", RegexOptions.Singleline)]
    private static partial Regex ElementPattern();
}
