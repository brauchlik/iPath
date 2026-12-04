using iPath.Domain.Communities;

namespace iPath.Domain.Tests.Communities;

// S1, rules S2 and S3 of the S1 report (project archive).
public sealed class SystemSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static SystemSettingsValues Values() => new(null, null, 30, 365, false, null, null, false);

    [Fact(Timeout = 60_000)]
    public void CreateDefaults_IsAValidObjectWithTheDefaults()
    {
        var settings = SystemSettings.CreateDefaults();

        settings.Id.Should().Be(SystemSettings.SingletonId);
        (settings.DraftRetentionDays, settings.EventLogRetentionDays, settings.ReadOnly, settings.ContactAddress, settings.ActiveLanguages)
            .Should().Be((30, 365, false, null, null));
        settings.ReadOnlyMessage.Should().Be(SystemSettings.DefaultReadOnlyMessage);
        SystemSettings.Validate(Values()).IsSuccess.Should().BeTrue("the defaults must pass the page's own validation");
    }

    [Theory(Timeout = 60_000)]
    [InlineData("not an address")]
    [InlineData("two@example.test, three@example.test")]
    [InlineData("x?bcc=someone@example.test")]
    [InlineData("a&b@example.test")]
    [InlineData("a%40b@example.test")]
    [InlineData("\"quoted\"@example.test")]
    public void Validate_ContactAddressThatIsNotOneAddress_Refused(string address)
    {
        SystemSettings.Validate(Values() with { ContactAddress = address }).Error.Should().Be(SettingsErrors.ContactAddress);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3651)]
    [InlineData(null)]
    public void Validate_RetentionOutOfRange_Refused(int? days)
    {
        SystemSettings.Validate(Values() with { DraftRetentionDays = days }).Error.Should().Be(SettingsErrors.DraftRetention);
        SystemSettings.Validate(Values() with { EventLogRetentionDays = days }).Error.Should().Be(SettingsErrors.EventLogRetention);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(1)]
    [InlineData(89)]
    public void Validate_EventLogRetentionBelowTheFloor_Refused_ButTheDraftRetentionMayBeShort(int days)
    {
        SystemSettings.Validate(Values() with { EventLogRetentionDays = days }).Error.Should().Be(SettingsErrors.EventLogRetention);
        SystemSettings.Validate(Values() with { DraftRetentionDays = days }).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Validate_EventLogRetentionAtTheFloor_Accepted()
    {
        SystemSettings.Validate(Values() with { EventLogRetentionDays = SystemSettings.MinEventLogRetentionDays }).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Validate_LanguagesAlwaysContainEnglish_SortedWithoutDuplicates()
    {
        var data = SystemSettings.Validate(Values() with { ActiveLanguages = ["fr", "de", "fr"] }).Value;

        data.ActiveLanguages.Should().Equal("de", "en", "fr");
    }

    [Theory(Timeout = 60_000)]
    [InlineData("DE")]
    [InlineData("german")]
    [InlineData("")]
    public void Validate_NotALanguageCode_Refused(string code)
    {
        SystemSettings.Validate(Values() with { ActiveLanguages = [code] }).Error.Should().Be(SettingsErrors.Languages);
    }

    [Fact(Timeout = 60_000)]
    public void Update_RecordsTheChangedFieldNamesOnly_AndNothingWhenNothingChanged()
    {
        var settings = SystemSettings.CreateDefaults();

        settings.Update(SystemSettings.Validate(Values()).Value, Now);
        settings.DomainEvents.Should().BeEmpty();
        settings.Update(SystemSettings.Validate(Values() with { ReadOnly = true, ReadOnlyMessage = "Back soon" }).Value, Now);

        settings.DomainEvents.Should().ContainSingle().Which.Should().BeEquivalentTo(new SystemSettingsChanged(["ReadOnly", "ReadOnlyMessage"], true, Now));
    }
}
