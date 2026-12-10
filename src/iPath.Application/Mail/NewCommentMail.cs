namespace iPath.Application.Mail;

// NOTIF5: one mail for one new comment on a case. The model holds the only values the mail may show, under the same switches as the new-case mail (NewCaseMail):
//   always: the group and its community, a link to the case, the link to the notification settings;
//   Author:      the commenter's shown name, only when the recipient's bell row would show it (the recipient sees the case now); null: the template says "a colleague";
//   Title:       the case title, only while the community's "case title in the subject" setting is on (and the "case details in mail subject" master);
//   BodySite, BodySiteCode, Material: only while the "case details in mail subject" master is on (they form the subject);
//   Text:        the comment's text as plain text (NewCommentText.Of), only while the community allows case content AND the person wants it AND the person may see the case.
// Never the case description, subtitle, accession number, images, the comment's form answers, other comments or blind opinions. Every value is data and goes out escaped (the
// HTML part) or as plain text.
public sealed record NewCommentMail(
    string GroupName,
    string CommunityName,
    string Link,
    string SettingsLink,
    string? Author,
    string? BodySite,
    string? Material,
    string? Title,
    string? BodySiteCode,
    string? Text) : IMailModel
{
    public const string Name = "NewComment";

    public static string TemplateName => Name;
}

// The subject, "New comment: <title> · <body region name> (<ICD-O code>) · <material>", built by the new-case rule (NewCaseSubject): only the title is cut, every part is one
// clean line; nothing left: "New comment in <group>".
public static class NewCommentSubject
{
    public static string Build(string language, NewCommentMail model)
    {
        var (lead, noDetails) = language switch
        {
            "de" => ("Neuer Kommentar:", "Neuer Kommentar in "),
            "fr" => ("Nouveau commentaire :", "Nouveau commentaire dans "),
            _ => ("New comment:", "New comment in "),
        };
        return NewCaseSubject.Compose(lead, noDetails, model.GroupName, model.Title, model.BodySite, model.BodySiteCode, model.Material);
    }
}

// The comment's text for the mail body: plain text with its line breaks (MailSafeText.CleanMultiline drops control and invisible formatting characters), at most MaxLength
// characters, cut at a word end with an ellipsis. It is data: the HTML part escapes it line by line.
public static class NewCommentText
{
    public const int MaxLength = 1500;

    public static string? Of(string? text)
    {
        if (MailSafeText.CleanMultiline(text) is not { } cleaned)
        {
            return null;
        }

        if (cleaned.Length <= MaxLength)
        {
            return cleaned;
        }

        var cut = MaxLength - 1;
        if (char.IsHighSurrogate(cleaned[cut - 1]))
        {
            cut--;
        }

        var head = cleaned[..cut];
        var boundary = head.LastIndexOfAny(['\n', ' ']);
        if (boundary >= cut * 3 / 4)
        {
            head = head[..boundary];
        }

        return head.TrimEnd() + "…";
    }
}
