using iPath.Domain.Common;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;

namespace iPath.Domain.Tests.Mail;

public sealed class MailMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("Ann <ann@example.test>")]
    [InlineData("ann@example.test, bob@example.test")]
    public void Queue_InvalidRecipient_ReturnsInvalidRecipient(string? recipient)
    {
        var result = Queue(recipient);

        result.Error.Should().Be(MailErrors.InvalidRecipient);
    }

    // Finding 11 of the A3 review: a finished mail keeps no template inputs (links, tokens).
    [Theory(Timeout = 60_000)]
    [InlineData(true)]
    [InlineData(false)]
    public void Finish_SucceededOrFailed_ClearsTheModel(bool succeeded)
    {
        var mail = Queue("ann@example.test").Value;
        mail.Start(Now, TimeSpan.FromMinutes(5));

        if (succeeded)
        {
            mail.Succeed(Now);
        }
        else
        {
            mail.Fail("rejected", Now);
        }

        mail.Model.Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void Retry_AttemptFailed_KeepsTheModelForTheNextAttempt()
    {
        var mail = Queue("ann@example.test").Value;
        var model = mail.Model;
        mail.Start(Now, TimeSpan.FromMinutes(5));

        mail.Retry("transient", Now.AddMinutes(1));

        mail.Model.Should().Be(model).And.NotBeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void Queue_ValidRecipient_IsQueuedAndDueNow()
    {
        var mail = Queue(" ann@example.test ").Value;

        mail.Should().BeEquivalentTo(new
        {
            Recipient = "ann@example.test",
            Status = JobStatus.Queued,
            Attempts = 0,
            NextAttemptOn = Now,
            Version = 0,
        });
        mail.IsDue(Now).Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Rendered_LongSubject_TruncatesToColumnLength()
    {
        var mail = Queue("ann@example.test").Value;

        mail.Rendered(new string('s', MailMessage.SubjectMaxLength + 1));

        mail.Subject.Should().HaveLength(MailMessage.SubjectMaxLength);
    }

    private static Result<MailMessage, Error> Queue(string? recipient) =>
        MailMessage.Queue(Guid.CreateVersion7(), "TestMail", "en", recipient, "{}", Now);
}
