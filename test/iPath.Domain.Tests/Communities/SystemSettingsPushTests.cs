using iPath.Domain.Communities;

namespace iPath.Domain.Tests.Communities;

// PUSH1: the push block of the system settings. The key is only ever the protected text; the audit event names fields and the switch.
public sealed class SystemSettingsPushTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    [Theory(Timeout = 60_000)]
    [InlineData("my-project-1a2b3")]
    [InlineData("abcd")]
    public void ValidatePush_ProjectId_IsKept(string id) => SystemSettings.ValidatePush(new PushValues(true, id)).Value.ProjectId.Should().Be(id);

    [Theory(Timeout = 60_000)]
    [InlineData("Bad_Project!")]
    [InlineData("../other")]
    [InlineData("UPPER")]
    [InlineData("-leading")]
    [InlineData("abc")]
    public void ValidatePush_NotAProjectId_IsRefused(string id) => SystemSettings.ValidatePush(new PushValues(true, id)).Error.Should().Be(PushErrors.ProjectId);

    [Fact(Timeout = 60_000)]
    public void ValidatePush_Blank_MeansNoneSaved() => SystemSettings.ValidatePush(new PushValues(false, "  ")).Value.ProjectId.Should().BeNull();

    [Fact(Timeout = 60_000)]
    public void UpdatePush_RecordsFieldNamesOnly_KeepsOrClearsTheProtectedKey_AndNothingWhenNothingChanged()
    {
        var settings = SystemSettings.CreateDefaults();
        settings.UpdatePush(new PushValues(false, null), null, false, Now);
        settings.DomainEvents.Should().BeEmpty();

        settings.UpdatePush(new PushValues(true, "my-project-1a2b3"), "PROTECTED-1", false, Now);
        settings.Settings.Should().BeEquivalentTo(new { PushEnabled = true, PushProjectId = "my-project-1a2b3", PushKeyProtected = "PROTECTED-1", PushKeySetOn = (DateTimeOffset?)Now });
        settings.DomainEvents.Should().ContainSingle().Which.Should().BeEquivalentTo(new PushSettingsChanged(["Enabled", "ProjectId", "Secret"], true, Now));
        settings.DomainEvents.Single().ToString().Should().NotContain("PROTECTED-1").And.NotContain("my-project");

        settings.UpdatePush(new PushValues(true, "my-project-1a2b3"), null, false, Now.AddDays(1));
        settings.Settings.PushKeyProtected.Should().Be("PROTECTED-1", "no new key keeps the stored one");
        settings.UpdatePush(new PushValues(false, "my-project-1a2b3"), null, true, Now.AddDays(2));
        settings.Settings.Should().BeEquivalentTo(new { PushEnabled = false, PushKeyProtected = (string?)null, PushKeySetOn = (DateTimeOffset?)null });
    }
}
