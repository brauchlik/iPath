using iPath.Infrastructure.Jobs;
using MailKit.Security;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Mail;

// The Mail:* configuration: where the sender looks when the system settings hold no outgoing mail server (OutgoingMailSource).
public sealed record MailSettings(
    string Host,
    int Port,
    SecureSocketOptions Security,
    string? Username,
    string? Password,
    string SenderAddress,
    string? SenderName,
    TimeSpan Timeout)
{
    public const string SectionName = "Mail";

    // The mail job queue ("Jobs:Mail"). Four retries over about two and a half hours, then the mail is failed.
    public static readonly JobQueueSettings QueueDefaults = new(
        Name: "Mail",
        PollInterval: TimeSpan.FromSeconds(30),
        Lease: TimeSpan.FromMinutes(5),
        Timeout: TimeSpan.FromMinutes(2),
        RetryDelays: [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)],
        RetentionDays: 7,
        Workers: 1);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(SenderAddress);

    public static MailSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var senderAddress = section.GetValue<string>(nameof(SenderAddress)) ?? string.Empty;
        return new MailSettings(
            section.GetValue(nameof(Host), "localhost")!,
            section.GetValue(nameof(Port), 25),
            section.GetValue(nameof(Security), SecureSocketOptions.Auto),
            section.GetValue<string>(nameof(Username)),
            section.GetValue<string>(nameof(Password)),
            senderAddress,
            section.GetValue<string>(nameof(SenderName)),
            section.GetValue(nameof(Timeout), TimeSpan.FromSeconds(30)));
    }

    // The generated record ToString would print the password.
    public override string ToString() => $"MailSettings {{ Host = {Host}, Port = {Port}, Security = {Security} }}";
}
