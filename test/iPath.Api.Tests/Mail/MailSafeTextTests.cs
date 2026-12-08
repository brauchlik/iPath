using iPath.Application.Mail;

namespace iPath.Api.Tests.Mail;

// NOTIF2: the one function that makes a value fit for a mail subject. No host.
public sealed class MailSafeTextTests
{
    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    [InlineData("\u200B\u202E\u0007")]
    public void Clean_NothingLeft_IsNull(string? text) => MailSafeText.Clean(text).Should().BeNull();

    [Fact(Timeout = 60_000)]
    public void Clean_LineBreaksAndSeparators_BecomeOneSpace_SoTheSubjectIsOneLine()
    {
        MailSafeText.Clean("Lung\r\nBcc: x@example.test\n\nbiopsy\u2028second\u2029third\u0085end").Should().Be("Lung Bcc: x@example.test biopsy second third end");
    }

    [Fact(Timeout = 60_000)]
    public void Clean_ControlBidiAndZeroWidthCharacters_AreRemoved_RunsOfSpacesCollapsed()
    {
        MailSafeText.Clean("  Sa\u0000m\u0007ple\u202E  \u200Bsite\u2066  one ").Should().Be("Sample site one");
    }

    [Fact(Timeout = 60_000)]
    public void Clean_Letters_AccentsAndAstralCharacters_AreKept()
    {
        MailSafeText.Clean("Zürich · Pièce 😀").Should().Be("Zürich · Pièce 😀");
        MailSafeText.Clean("a\uD800b").Should().Be("ab", "a lone surrogate is dropped");
    }

    [Fact(Timeout = 60_000)]
    public void Clean_LongText_IsCappedWithAnEllipsis_AndNeverCutsAPairInHalf()
    {
        var text = new string('x', 250);
        var cleaned = MailSafeText.Clean(text)!;
        cleaned.Should().HaveLength(MailSafeText.MaxLength).And.EndWith("…");

        var emoji = MailSafeText.Clean(new string('x', MailSafeText.MaxLength - 2) + "😀😀😀")!;
        emoji.Length.Should().BeLessThanOrEqualTo(MailSafeText.MaxLength);
        emoji.Should().EndWith("…");
        emoji.Where(char.IsSurrogate).Count().Should().Be(0, "the cut falls before the pair");

        MailSafeText.Clean(text, 20)!.Should().HaveLength(20);
        MailSafeText.Clean(new string('x', MailSafeText.MaxLength))!.Should().HaveLength(MailSafeText.MaxLength).And.NotEndWith("…");
    }
}
