using iPath.Domain.Accounts;

namespace iPath.Domain.Tests.Accounts;

public sealed class UserProfileTests
{
    private static readonly ProfileValues Empty = new(null, null, null, null, null, null, null, null, null, null);

    [Theory(Timeout = 60_000)]
    [InlineData(null, "Lovelace", "FirstName")]
    [InlineData("Ada", "  ", "FamilyName")]
    public void Create_NameMissing_ReturnsValidationErrorForThatField(string? firstName, string? familyName, string field)
    {
        var result = UserProfile.Create(Guid.CreateVersion7(), firstName, familyName);

        result.Error.Code.Should().Be("Profile.NamesRequired");
        result.Error.ValidationErrors.Should().ContainKey(field).And.HaveCount(1);
    }

    [Fact(Timeout = 60_000)]
    public void Create_NamesWithSpaces_StoresThemTrimmed()
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "  Ada ", " Lovelace").Value;

        profile.Should().BeEquivalentTo(new { FirstName = "Ada", FamilyName = "Lovelace", Specialisation = (string?)null });
    }

    // N1a P1, P3: allowed by default; an update that does not carry the preference (null) keeps the stored one.
    [Theory(Timeout = 60_000)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void Update_MessagePreference_NullKeepsTheStoredOne(bool? sent, bool stored, bool expected)
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "Ada", "Lovelace").Value;
        profile.InAppMessagesBlocked.Should().BeFalse();
        profile.Update(profile.ToValues() with { InAppMessagesBlocked = stored });

        profile.Update(Empty with { FirstName = "Grace", FamilyName = "Hopper", InAppMessagesBlocked = sent });

        profile.InAppMessagesBlocked.Should().Be(expected);
        profile.FirstName.Should().Be("Grace");
    }

    [Fact(Timeout = 60_000)]
    public void Update_DefaultNotificationFilter_IsKept_AndEmptyReadsAsNone()
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "Ada", "Lovelace").Value;
        profile.NotificationBodySites.Should().BeEmpty();
        profile.SetNotificationBodySites(["C34", "C18"]);

        profile.Update(Empty with { FirstName = "Grace", FamilyName = "Hopper" });

        profile.NotificationBodySites.Should().Equal("C34", "C18");
        profile.SetNotificationBodySites([]);
        profile.NotificationBodySites.Should().BeEmpty();
    }

    // TASKMAIL1: off by default, and iPath-owned: Update (the profile form, the legacy refresh) keeps it.
    [Fact(Timeout = 60_000)]
    public void Update_EmailTaskAlerts_DefaultOff_IsKept()
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "Ada", "Lovelace").Value;
        profile.EmailTaskAlerts.Should().BeFalse();
        profile.SetEmailTaskAlerts(true);

        profile.Update(Empty with { FirstName = "Grace", FamilyName = "Hopper" });

        profile.EmailTaskAlerts.Should().BeTrue();
        profile.FirstName.Should().Be("Grace");
    }

    // NOTIF3: the two opt-in mail switches are off for a new profile, iPath-owned and kept by Update.
    [Fact(Timeout = 60_000)]
    public void Update_EmailNewCasesAndUnreadMessages_DefaultOff_AreKept()
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "Ada", "Lovelace").Value;
        profile.EmailNewCases.Should().BeFalse();
        profile.EmailUnreadMessages.Should().BeFalse();
        profile.SetEmailNewCases(true);
        profile.SetEmailUnreadMessages(true);

        profile.Update(Empty with { FirstName = "Grace", FamilyName = "Hopper" });

        profile.EmailNewCases.Should().BeTrue();
        profile.EmailUnreadMessages.Should().BeTrue();
    }

    // NOTIF3: a profile JSON stored before the two switches existed has no such properties: it reads as e-mail OFF (opt-in), never on.
    [Fact(Timeout = 60_000)]
    public void ProfileData_StoredBeforeTheMailSwitches_ReadsAsOff()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<ProfileData>("{\"FirstName\":\"Ada\",\"EmailTaskAlerts\":false,\"NotificationBodySites\":[\"C34\"]}")!;

        old.EmailNewCases.Should().BeFalse();
        old.EmailUnreadMessages.Should().BeFalse();
        old.FirstName.Should().Be("Ada");
    }

    [Fact(Timeout = 60_000)]
    public void Update_FieldTooLong_ReturnsErrorAndChangesNothing()
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "Ada", "Lovelace").Value;

        var result = profile.Update(Empty with { FirstName = "Grace", Initials = new string('x', 11) });

        result.Error.ValidationErrors.Should().ContainKey("Initials").And.HaveCount(1);
        profile.FirstName.Should().Be("Ada");
    }

    [Fact(Timeout = 60_000)]
    public void Update_BlankValues_StoredAsMissing()
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "Ada", "Lovelace").Value;

        profile.Update(Empty with { FirstName = "Ada", FamilyName = "Lovelace", City = "   " });

        profile.City.Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void MissingFields_RequiredSetting_ListsOnlyTheEmptyRequiredFields()
    {
        var profile = UserProfile.Create(Guid.CreateVersion7(), "Ada", "Lovelace").Value;
        profile.Update(Empty with { FirstName = "Ada", FamilyName = "Lovelace", City = "London" });

        var missing = profile.MissingFields([ProfileField.FirstName, ProfileField.City, ProfileField.Specialisation, ProfileField.Phone]);

        missing.Should().Equal(ProfileField.Specialisation, ProfileField.Phone);
    }
}
