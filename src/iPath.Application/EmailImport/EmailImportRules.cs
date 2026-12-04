using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace iPath.Application.EmailImport;

public enum IncomingKind
{
    Normal,
    AutoReply,
    Bounce,
}

public enum SenderAuthentication
{
    Passed,
    Failed,

    // The provider added no Authentication-Results header: the check cannot work (and the mailbox should have it off).
    Absent,
}

// What a bounce says about one address: the recipient and the SMTP status (x.y.z).
public sealed record BounceNotice(string Recipient, string Status);

// EMAILIN1: the rules that need no database or server, so they are plain unit tests.
public static partial class EmailImportRules
{
    public const int TotalSkippedNamed = 10;

    public static string MessageKey(string mailboxId, MailboxMessageRef message)
    {
        var id = message.MessageId?.Trim().Trim('<', '>').Trim();
        var basis = string.IsNullOrEmpty(id) ? "handle:" + message.Handle : "id:" + id;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(mailboxId + "\n" + basis)));
    }

    // Automatic answers and bounces are never cases: the headers machines set (RFC 3834 and the habits of the common mailers), a delivery report, an empty
    // Return-Path, and a subject that is an out-of-office text. Reason is a stable code.
    public static IncomingKind Classify(IncomingMessage message, out string? reason)
    {
        reason = null;
        if (message.DeliveryReport is not null)
        {
            reason = "Bounce";
            return IncomingKind.Bounce;
        }

        var local = message.FromAddress?.Split('@')[0].ToLowerInvariant();
        if (local is "mailer-daemon" or "postmaster")
        {
            reason = "Bounce";
            return IncomingKind.Bounce;
        }

        if (Header(message.Headers, "Auto-Submitted") is { } auto && !auto.StartsWith("no", StringComparison.OrdinalIgnoreCase))
        {
            reason = "AutoSubmitted";
            return IncomingKind.AutoReply;
        }

        if (Header(message.Headers, "Precedence") is { } precedence && PrecedenceAuto().IsMatch(precedence))
        {
            reason = "Precedence";
            return IncomingKind.AutoReply;
        }

        if (message.Headers.Any(h => h.Name.Equals("X-Autoreply", StringComparison.OrdinalIgnoreCase) || h.Name.Equals("X-Autorespond", StringComparison.OrdinalIgnoreCase)))
        {
            reason = "AutoReply";
            return IncomingKind.AutoReply;
        }

        if (Header(message.Headers, "Return-Path") is { } path && path.Trim() == "<>")
        {
            reason = "EmptyReturnPath";
            return IncomingKind.AutoReply;
        }

        if (AutoSubject().IsMatch(message.Subject.Trim()))
        {
            reason = "AutoReply";
            return IncomingKind.AutoReply;
        }

        return IncomingKind.Normal;
    }

    // The first (topmost, so the receiving provider's own) value of a header, unfolded; null when there is none.
    public static string? Header(IReadOnlyList<MessageHeader> headers, string name)
    {
        var found = headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return found is null ? null : Unfold(found.Value);
    }

    private static string Unfold(string value) => Whitespace().Replace(value, " ").Trim();

    // "Require SPF or DKIM pass": the receiving provider's Authentication-Results header (the topmost one; a sender cannot put a header above the provider's).
    // Present, and no spf=pass or dkim=pass for the From address's domain: Failed. No such header: Absent.
    public static SenderAuthentication Authenticate(IReadOnlyList<MessageHeader> headers, string? fromAddress)
    {
        if (Header(headers, "Authentication-Results") is not { } results)
        {
            return SenderAuthentication.Absent;
        }

        var fromDomain = DomainOf(fromAddress);
        if (fromDomain is null)
        {
            return SenderAuthentication.Failed;
        }

        // The first segment is the server's own name; every other one is one method's result and its properties.
        foreach (var segment in results.Split(';').Skip(1))
        {
            var method = Method().Match(segment);
            if (!method.Success || !method.Groups[2].Value.Equals("pass", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var kind = method.Groups[1].Value.ToLowerInvariant();
            var properties = Property().Matches(segment).ToDictionary(m => m.Groups[1].Value.ToLowerInvariant(), m => m.Groups[2].Value, StringComparer.Ordinal);
            var domain = kind == "spf"
                ? DomainOf(properties.GetValueOrDefault("smtp.mailfrom"))
                : DomainOf(properties.GetValueOrDefault("header.d")) ?? DomainOf(properties.GetValueOrDefault("header.i"));
            if (domain is not null && Related(domain, fromDomain))
            {
                return SenderAuthentication.Passed;
            }
        }

        return SenderAuthentication.Failed;
    }

    // The part after the last @ (or the whole text, for a bare domain), lower case; null when empty.
    private static string? DomainOf(string? text)
    {
        var domain = text?.Trim().Trim('"', '<', '>', ';', ',').Split('@')[^1].Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(domain) ? null : domain;
    }

    private static bool Related(string a, string b) => a == b || a.EndsWith("." + b, StringComparison.Ordinal) || b.EndsWith("." + a, StringComparison.Ordinal);

    // A tag "[name]" in the subject picks the group (by its name, case does not matter); it is taken out of the title. The first bracket pair counts.
    public static (string Title, string? Tag) SplitSubject(string? subject)
    {
        var text = Whitespace().Replace(subject ?? string.Empty, " ").Trim();
        var tag = Tag().Match(text);
        if (!tag.Success)
        {
            return (text, null);
        }

        var name = tag.Groups[1].Value.Trim();
        var title = Whitespace().Replace(text.Remove(tag.Index, tag.Length), " ").Trim();
        return (title, name.Length == 0 ? null : name);
    }

    public static string GroupKey(string name) => iPath.Domain.Groups.Group.Normalize(Whitespace().Replace(name, " "));

    // What a delivery report says: a permanent failure (Action: failed, Status 5.x.x) for a recipient, or nothing (a delay, a temporary status, no address).
    public static IReadOnlyList<BounceNotice> Bounces(string report)
    {
        var notices = new List<BounceNotice>();

        // A report has one block for the message and one per recipient, blank line between; the per-recipient blocks carry Final-Recipient.
        foreach (var block in BlankLine().Split(report))
        {
            var recipient = FinalRecipient().Match(block);
            var status = StatusLine().Match(block);
            var action = ActionLine().Match(block);
            if (recipient.Success && status.Success && action.Success && action.Groups[1].Value.Equals("failed", StringComparison.OrdinalIgnoreCase))
            {
                notices.Add(new BounceNotice(recipient.Groups[1].Value.ToLowerInvariant(), status.Groups[1].Value));
            }
        }

        return notices;
    }

    // The status codes that say the address does not exist: the same ones as the sender's own rule (MailRejectedException.AddressDoesNotExist).
    public static bool AddressDoesNotExist(string status) => status is "5.1.1" or "5.1.2" or "5.1.3" or "5.1.6" or "5.1.10";

    public static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^(bulk|junk|list|auto_reply)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PrecedenceAuto();

    [GeneratedRegex(@"^(?:(?:re|aw|antw|sv|vs|fw|fwd|wg)\s*:\s*)*(?:auto(?:matic|matische|matique)?[ -]?(?:reply|response|antwort|r.ponse)|out of (?:the )?office|abwesenheit|abwesend|r.ponse automatique|respuesta autom.tica|risposta automatica)", RegexOptions.IgnoreCase)]
    private static partial Regex AutoSubject();

    [GeneratedRegex(@"\b(spf|dkim)\s*=\s*([A-Za-z]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Method();

    [GeneratedRegex(@"\b((?:smtp|header)\.[a-z]+)\s*=\s*(""[^""]*""|[^\s;()]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Property();

    [GeneratedRegex(@"\[([^\[\]]{1,100})\]")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\r?\n[ \t]*\r?\n")]
    private static partial Regex BlankLine();

    [GeneratedRegex(@"^Final-Recipient:\s*rfc822;\s*<?([^\s<>;]+@[^\s<>;]+)>?", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex FinalRecipient();

    [GeneratedRegex(@"^Status:\s*(\d\.\d{1,3}\.\d{1,3})", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex StatusLine();

    [GeneratedRegex(@"^Action:\s*(\w+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ActionLine();
}
