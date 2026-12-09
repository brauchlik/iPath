using iPath.Application.Mail;

namespace iPath.Api.Tests.Mail;

// NOTIF4: the subject of the new-case mail, "New case: <title> · <body region name> (<code>) · <material>". No host.
public sealed class NewCaseSubjectTests
{
    private const string Group = "Sample group";

    private static string Build(string language = "en", string? title = null, string? site = null, string? code = null, string? material = null) =>
        NewCaseSubject.Build(language, Group, title, site, code, material);

    [Theory(Timeout = 60_000)]
    [InlineData("en", "New case: Left breast excision · Breast (C50.4) · Histology")]
    [InlineData("de", "Neuer Fall: Left breast excision · Breast (C50.4) · Histology")]
    [InlineData("fr", "Nouveau cas : Left breast excision · Breast (C50.4) · Histology")]
    public void Build_AllPartsPresent_TitleRegionCodeMaterial_InTheRecipientsLanguage(string language, string expected) =>
        Build(language, "Left breast excision", "Breast", "C50.4", "Histology").Should().Be(expected);

    [Fact(Timeout = 60_000)]
    public void Build_PartsMissing_AreLeftOutCleanly_NoStraySeparatorsOrEmptyParentheses()
    {
        Build(title: null, site: "Breast", code: "C50.4", material: "Histology").Should().Be("New case: Breast (C50.4) · Histology");
        Build(title: "T", site: null, code: null, material: "Histology").Should().Be("New case: T · Histology");
        Build(title: "T", site: "Breast", code: "C50.4", material: null).Should().Be("New case: T · Breast (C50.4)");
        Build(title: "T", site: null, code: "C50.4", material: "Histology").Should().Be("New case: T · C50.4 · Histology", "a code without a name stands alone, no empty parentheses");
        Build(title: "T", site: "Breast", code: null, material: "Histology").Should().Be("New case: T · Breast · Histology");
        Build(title: "T", site: "C50.4", code: "C50.4", material: null).Should().Be("New case: T · C50.4", "a name that is the code is not repeated");
        Build(title: "T").Should().Be("New case: T");
        Build().Should().Be($"New case in {Group}");
        Build("de").Should().Be($"Neuer Fall in {Group}");
        Build("fr").Should().Be($"Nouveau cas dans {Group}");
        Build(title: "   ", site: " ", code: "", material: "\u200B").Should().Be($"New case in {Group}", "parts that are only white space or invisible characters are missing");
    }

    [Fact(Timeout = 60_000)]
    public void Build_TitleOff_StillHasTheRegionNameAndTheCode() =>
        Build(title: null, site: "Brust", code: "C50.4", material: "Histologie").Should().Be("New case: Brust (C50.4) · Histologie");

    [Fact(Timeout = 60_000)]
    public void Build_LongTitle_IsCutFirst_WithAnEllipsis_NeverTheRegionCodeOrMaterial()
    {
        var subject = Build(title: new string('x', 200), site: "Breast", code: "C50.4", material: "Histology");
        subject.Length.Should().BeLessThanOrEqualTo(NewCaseSubject.MaxLength);
        subject.Should().EndWith(" · Breast (C50.4) · Histology").And.StartWith("New case: x").And.Contain("…");

        var long2 = Build("de", title: string.Join(' ', Enumerable.Repeat("Mamma-Probeexzision", 10)), site: "Brust", code: "C50.4", material: "Histologie");
        long2.Length.Should().BeLessThanOrEqualTo(NewCaseSubject.MaxLength);
        long2.Should().EndWith(" · Brust (C50.4) · Histologie").And.Contain("…");
    }

    [Fact(Timeout = 60_000)]
    public void Build_NoRoomForAUsefulTitle_DropsTheTitle_NotTheOtherParts()
    {
        var region = new string('R', 95);
        var subject = Build(title: "A long case title", site: region, code: "C50.4", material: "Histology");
        subject.Should().Be($"New case: {region} (C50.4) · Histology");
    }

    [Fact(Timeout = 60_000)]
    public void Build_TitleWithControlCharactersAndLineBreaks_IsOneLine_NoHeaderCanBeAdded()
    {
        var subject = Build(title: "Case\r\nBcc: attacker@example.test\r\nX-Evil: 1\u0000\u0007\u202E end", site: "Breast", code: "C50.4", material: "Histology");
        subject.Should().NotContain("\r").And.NotContain("\n").And.NotContain("\u0000").And.NotContain("\u202E");
        subject.Should().StartWith("New case: Case Bcc: attacker@example.test X-Evil: 1 end · Breast", "the text stays one line; it can never start a new header line");
        subject.Where(char.IsControl).Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void Build_TitleWithTheSeparator_IsKeptAsText()
    {
        Build(title: "A · B", site: "Breast", code: "C50.4", material: "Histology").Should().Be("New case: A · B · Breast (C50.4) · Histology");
    }

    [Fact(Timeout = 60_000)]
    public void Build_TitleOfOnlyAstralCharacters_IsNeverCutInsideAPair()
    {
        var subject = Build(title: string.Concat(Enumerable.Repeat("😀", 70)), site: "Breast", code: "C50.4", material: "Histology");
        subject.Length.Should().BeLessThanOrEqualTo(NewCaseSubject.MaxLength);
        subject.Where(char.IsSurrogate).Count().Should().Be(subject.Count(char.IsHighSurrogate) * 2, "every surrogate has its partner");
    }

    [Fact(Timeout = 60_000)]
    public void Build_EmptyGroupName_FallsBackToTheProductName() =>
        NewCaseSubject.Build("en", " ", null, null, null, null).Should().Be("New case in iPath");
}
