using iPath.Domain.Common;

namespace iPath.Application.Mail;

public sealed record TestMailModel(string RecipientName, string Message) : IMailModel
{
    public static string TemplateName => "TestMail";
}

// The sample mail: checks the whole path (queue, render, SMTP). No endpoint sends it in A2.
public sealed record SendTestMail(string? Recipient, string RecipientName, string Message);

public static class SendTestMailHandler
{
    public static Result<Guid, Error> Handle(SendTestMail command, IMailQueue mail) =>
        mail.Enqueue(command.Recipient, new TestMailModel(command.RecipientName, command.Message));
}
