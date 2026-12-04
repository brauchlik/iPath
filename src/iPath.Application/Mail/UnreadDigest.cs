namespace iPath.Application.Mail;

// E1 rules D2 and D3: the count and the link, nothing else. No message text, no sender, no case title.
public sealed record UnreadDigestMail(string UserName, int Count, string Link) : IMailModel
{
    public const string Name = "UnreadDigest";

    public static string TemplateName => Name;
}
