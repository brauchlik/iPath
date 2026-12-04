namespace iPath.Application.Mail;

// NOTIF1 rule D2: per group the number of case events, the group's name (and its community's) and a link to the group, nothing else. No case
// title, no person name, no text, no body site.
public sealed record NotificationSummaryLine(int Count, string GroupName, string CommunityName, string Link);

public sealed record NotificationSummaryMail(string UserName, IReadOnlyList<NotificationSummaryLine> Groups) : IMailModel
{
    public const string Name = "NotificationSummary";

    public static string TemplateName => Name;
}
