namespace iPath.Application.Mail;

// TASKMAIL1: one mail for one task bell row of a person who switched "Email me about tasks" on. It says the event in plain words (Kind is the
// NotificationKind name of the row), the group and its community, for a proposal the deadline (already written out in the server's time zone) and a
// link to the case. Never the case title, a person, a note or reason, a body site or any case text.
public sealed record TaskEventMail(string UserName, string Kind, string GroupName, string CommunityName, string? Deadline, string Link) : IMailModel
{
    public const string Name = "TaskEvent";

    public static string TemplateName => Name;
}
