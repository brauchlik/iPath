using iPath.Api.Tests.Infrastructure;
using iPath.Application.EmailImport;
using iPath.Infrastructure.EmailImport;
using MimeKit;

namespace iPath.Api.Tests.EmailImport;

// EMAILIN1: the rules that need no host: the Authentication-Results check, the subject tag, the delivery report, the message key and the HTML reduced to text.
public sealed class EmailImportRulesTests
{
    private static IReadOnlyList<MessageHeader> Results(string value) => [new MessageHeader("Authentication-Results", value)];

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("mx.google.com; dkim=pass header.i=@example.org header.s=20230601; spf=pass (google.com: domain of a@example.org designates 1.2.3.4 as permitted sender) smtp.mailfrom=a@example.org; dmarc=pass header.from=example.org", SenderAuthentication.Passed)]
    [InlineData("mx.example.net; spf=fail smtp.mailfrom=a@example.org; dkim=none", SenderAuthentication.Failed)]
    [InlineData("mx.example.net; spf=softfail smtp.mailfrom=a@example.org", SenderAuthentication.Failed)]
    [InlineData("mx.example.net; spf=pass smtp.mailfrom=bounce.other.net", SenderAuthentication.Failed)]
    [InlineData("mx.example.net; dkim=pass header.d=mail.example.org", SenderAuthentication.Passed)]
    [InlineData("mx.example.net; dkim=pass header.d=example.org.evil.net", SenderAuthentication.Failed)]
    [InlineData("mx.example.net; none", SenderAuthentication.Failed)]
    public void Authenticate_ReadsSpfAndDkimForTheFromDomain(string header, SenderAuthentication expected) =>
        EmailImportRules.Authenticate(Results(header), "a@example.org").Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Authenticate_WithoutTheHeader_IsAbsent_AndOnlyTheTopmostHeaderCounts()
    {
        EmailImportRules.Authenticate([], "a@example.org").Should().Be(SenderAuthentication.Absent);
        EmailImportRules.Authenticate(
            [new MessageHeader("Authentication-Results", "mx.example.net; spf=fail smtp.mailfrom=a@example.org"), new MessageHeader("Authentication-Results", "forged; spf=pass smtp.mailfrom=a@example.org")],
            "a@example.org").Should().Be(SenderAuthentication.Failed, "a header a sender put below the provider's is not believed");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("[Dermatopathology] Left arm, 3 mm", "Left arm, 3 mm", "Dermatopathology")]
    [InlineData("Left arm [Group One]  excision", "Left arm excision", "Group One")]
    [InlineData("No tag here", "No tag here", null)]
    [InlineData("[] empty tag", "[] empty tag", null)]
    public void SplitSubject_TakesTheFirstTagOutOfTheTitle(string subject, string title, string? tag) =>
        EmailImportRules.SplitSubject(subject).Should().Be((title, tag));

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Bounces_ReadsPermanentFailuresOnly()
    {
        var report = "Reporting-MTA: dns; mx.example.test\n\nFinal-Recipient: rfc822; gone@example.org\nAction: failed\nStatus: 5.1.1\n\nFinal-Recipient: rfc822; full@example.org\nAction: delayed\nStatus: 4.2.2\n\nFinal-Recipient: rfc822; blocked@example.org\nAction: failed\nStatus: 5.7.1\n";

        var notices = EmailImportRules.Bounces(report);

        notices.Should().BeEquivalentTo([new BounceNotice("gone@example.org", "5.1.1"), new BounceNotice("blocked@example.org", "5.7.1")]);
        notices.Where(n => EmailImportRules.AddressDoesNotExist(n.Status)).Should().ContainSingle().Which.Recipient.Should().Be("gone@example.org");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void MessageKey_IsTheHashOfTheMessageId_PerMailbox()
    {
        var a = EmailImportRules.MessageKey("box-a", new MailboxMessageRef("1", "<x@example.org>", null));

        a.Should().HaveLength(64).And.NotContain("example.org");
        EmailImportRules.MessageKey("box-a", new MailboxMessageRef("99", " x@example.org ", null)).Should().Be(a, "the folder's own id and the angle brackets do not matter when there is a Message-ID");
        EmailImportRules.MessageKey("box-b", new MailboxMessageRef("1", "<x@example.org>", null)).Should().NotBe(a);
        EmailImportRules.MessageKey("box-a", new MailboxMessageRef("1", null, null)).Should().NotBe(EmailImportRules.MessageKey("box-a", new MailboxMessageRef("2", null, null)));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void IncomingMessage_FromHtmlOnlyMail_IsPlainText_WithoutScriptsOrRemoteContent()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("A", "A@Example.org"));
        message.Subject = "Case";
        message.Body = new BodyBuilder
        {
            HtmlBody = "<html><head><style>p{color:red}</style><title>t</title></head><body><script>alert('x')</script><p>First <b>line</b></p><p>Second<br>line</p><img src=\"https://tracker.example.net/p.gif\"><ul><li>one</li><li>two</li></ul></body></html>",
        }.ToMessageBody();

        var incoming = IncomingMessageFactory.From(message);

        incoming.FromAddress.Should().Be("a@example.org");
        incoming.Text.Should().Be("First line\n\nSecond\nline\n\n- one\n\n- two");
        incoming.Text.Should().NotContain("alert").And.NotContain("tracker").And.NotContain("color");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task IncomingMessage_ReadsAttachmentsAndDeliveryReports()
    {
        var builder = new BodyBuilder { TextBody = "See attached." };
        builder.Attachments.Add("scan.png", [1, 2, 3, 4], new ContentType("image", "png"));
        var message = new MimeMessage { Subject = "With file", Body = builder.ToMessageBody() };
        message.From.Add(new MailboxAddress("A", "a@example.org"));

        var incoming = IncomingMessageFactory.From(message);

        incoming.Text.Should().Be("See attached.");
        var attachment = incoming.Attachments.Should().ContainSingle().Subject;
        attachment.FileName.Should().Be("scan.png");
        await using var stream = await attachment.OpenAsync(CancellationToken.None);
        stream.Length.Should().Be(4);
        incoming.DeliveryReport.Should().BeNull();
    }
}
