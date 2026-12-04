using iPath.Application.CaseAssist;

namespace iPath.Api.Tests.CaseAssist;

// AI1a, design 2.5: the scan of the text that would be sent. Only counts per pattern come out; a hit never does.
public sealed class LeakCheckTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Please contact john.doe@example.org about the slide.", LeakCheck.Email)]
    [InlineData("Rückruf unter +41 79 123 45 67 bitte.", LeakCheck.Phone)]
    [InlineData("Rappeler le 079 123 45 67 svp.", LeakCheck.Phone)]
    [InlineData("Call 0041 44 123 45 67.", LeakCheck.Phone)]
    [InlineData("Number +49 170 1234567 given.", LeakCheck.Phone)]
    [InlineData("AHV 756.1234.5678.97 vorhanden.", LeakCheck.InsuranceNumber)]
    [InlineData("Patient geb. 14.03.1961 mit Hautläsion.", LeakCheck.BirthDate)]
    [InlineData("born 1961-03-14, skin lesion", LeakCheck.BirthDate)]
    [InlineData("Date of birth: 14/03/1961", LeakCheck.BirthDate)]
    [InlineData("née le 14.03.1961", LeakCheck.BirthDate)]
    [InlineData("Herr Müller hat eine Läsion am Arm.", LeakCheck.Salutation)]
    [InlineData("Mrs Jones noticed a lump.", LeakCheck.Salutation)]
    [InlineData("Mme Dupont présente une lésion.", LeakCheck.Salutation)]
    [InlineData("Seen by Dr. Meier last week.", LeakCheck.Salutation)]
    public void Scan_PatternPresent_CountsThatPatternOnly(string text, string pattern)
    {
        var hits = LeakCheck.Scan(text);

        hits.Should().ContainKey(pattern).WhoseValue.Should().Be(1);
        hits.Keys.Should().BeEquivalentTo([pattern]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Skin lesion on the left forearm, 8 mm, slowly growing since 2023.")]
    [InlineData("Hautläsion am linken Unterarm, 8 mm, seit 2023 wachsend.")]
    [InlineData("Lésion cutanée de l'avant-bras gauche, depuis 2023.")]
    [InlineData("Dr. med. referral note without a name; Frau mit Läsion am Arm.")]
    [InlineData("Specimen 12.03.2024, block A3, 0.5 cm margin, grade 2.")]
    public void Scan_PlainClinicalText_NoHit(string text) => LeakCheck.Scan(text).Should().BeEmpty();

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Scan_TitleSubtitleAndCaseType_AreScannedToo()
    {
        var hits = LeakCheck.Scan(new AssistCase("Case of Herr Keller", "mail a@example.org", "Histology", "Skin lesion."));

        hits.Should().BeEquivalentTo(new Dictionary<string, int> { [LeakCheck.Salutation] = 1, [LeakCheck.Email] = 1 });
    }
}
