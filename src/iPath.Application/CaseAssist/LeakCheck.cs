using System.Text.RegularExpressions;

namespace iPath.Application.CaseAssist;

// A cheap scan of the text that would be sent to a model. Cases must not hold patient data, but a sender may still type a name: a hit stops the
// call. Only the count per pattern is ever recorded, never the hit. False positives ("Dr. Meier" in a referral note) only cost a suggestion.
public static partial class LeakCheck
{
    public const string Email = "email";
    public const string Phone = "phone";
    public const string InsuranceNumber = "insurance-number";
    public const string BirthDate = "birth-date";
    public const string Salutation = "salutation";

    private const string BirthWord = @"(?<!\p{L})(?:geb\.|geboren|geburtsdatum|born|dob|date\s+of\s+birth|né|née|date\s+de\s+naissance)(?!\p{L})";
    private const string FullDate = @"(?:\d{1,2}[./-]\d{1,2}[./-]\d{2,4}|\d{4}-\d{2}-\d{2})";

    public static IReadOnlyDictionary<string, int> Scan(AssistCase @case) =>
        Scan(string.Join('\n', @case.Title, @case.Subtitle, @case.CaseType, @case.Text));

    public static IReadOnlyDictionary<string, int> Scan(string text)
    {
        var hits = new Dictionary<string, int>();
        Add(hits, Email, Mail().Count(text));
        Add(hits, Phone, Swiss().Count(text) + International().Count(text));
        Add(hits, InsuranceNumber, Ahv().Count(text));
        Add(hits, BirthDate, BirthThenDate().Count(text) + DateThenBirth().Count(text));
        Add(hits, Salutation, Greeting().Count(text));
        return hits;
    }

    private static void Add(Dictionary<string, int> hits, string pattern, int count)
    {
        if (count > 0)
        {
            hits[pattern] = count;
        }
    }

    [GeneratedRegex(@"[\p{L}\p{N}._%+-]+@[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+")]
    private static partial Regex Mail();

    // +41, 0041 or a leading 0, then 9 to 11 digits with spaces, dots, slashes or dashes between them.
    [GeneratedRegex(@"(?<![\d+])(?:\+41|0041|0)(?:[ ./-]?\d){9,11}(?!\d)")]
    private static partial Regex Swiss();

    // Any other international form: a plus sign and digits.
    [GeneratedRegex(@"(?<!\d)\+(?!41)\d{1,3}(?:[ ./-]?\d){6,12}(?!\d)")]
    private static partial Regex International();

    [GeneratedRegex(@"(?<!\d)756[. ]?\d{4}[. ]?\d{4}[. ]?\d{2}(?!\d)")]
    private static partial Regex Ahv();

    [GeneratedRegex(BirthWord + @"[^\n\d]{0,20}" + FullDate, RegexOptions.IgnoreCase)]
    private static partial Regex BirthThenDate();

    [GeneratedRegex(FullDate + @"[^\n\d]{0,20}" + BirthWord, RegexOptions.IgnoreCase)]
    private static partial Regex DateThenBirth();

    [GeneratedRegex(@"(?<!\p{L})(?:(?:Herr|Frau|Mr|Mrs|Ms|Dr|Prof|Mme)\.?|M\.)\s+\p{Lu}\p{L}+")]
    private static partial Regex Greeting();
}
