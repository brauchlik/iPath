using iPath.Domain.Common;
using iPath.Domain.Communities;

namespace iPath.Domain.Tests.Communities;

public sealed class CommunityTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_NameMissing_ReturnsNameRequired(string? name)
    {
        var result = Create(Values() with { Name = name });

        result.Error.Should().Be(CommunityErrors.NameRequired);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(2)]
    [InlineData(101)]
    public void Create_NameLengthOutOfRange_ReturnsNameLength(int length)
    {
        var result = Create(Values() with { Name = new string('a', length) });

        result.Error.Should().Be(CommunityErrors.NameLength);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(3)]
    [InlineData(100)]
    public void Create_NameLengthAtBoundary_Succeeds(int length)
    {
        var result = Create(Values() with { Name = new string('a', length) });

        result.IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Create_NameWithSurroundingWhitespace_TrimsName()
    {
        var result = Create(Values() with { Name = "  Pathology  " });

        result.Value.Name.Should().Be("Pathology");
    }

    [Fact(Timeout = 60_000)]
    public void Create_ValidName_NormalizesNameToUpperInvariant()
    {
        var result = Create(Values() with { Name = "Example Pathology" });

        result.Value.NormalizedName.Should().Be("EXAMPLE PATHOLOGY");
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("  ")]
    public void Create_BlankDescriptionOrPortalText_StoresNull(string? text)
    {
        var result = Create(Values() with { Description = text, PortalText = text });

        result.Value.Should().BeEquivalentTo(new { Description = (string?)null, PortalText = (string?)null });
    }

    [Fact(Timeout = 60_000)]
    public void Create_ValidValues_RaisesCommunityCreatedWithNameAndSlug()
    {
        var id = Guid.CreateVersion7();

        var result = Community.Create(id, Values(), Now);

        result.Value.DomainEvents.Should().ContainSingle()
            .Which.Should().Be(new CommunityCreated(id, "Pathology", "pathology", Now));
    }

    [Fact(Timeout = 60_000)]
    public void Create_DescriptionTooLong_ReturnsDescriptionLength()
    {
        var result = Create(Values() with { Description = new string('d', Community.DescriptionMaxLength + 1) });

        result.Error.Should().Be(CommunityErrors.DescriptionLength);
    }

    [Fact(Timeout = 60_000)]
    public void Create_DescriptionAtMaxLength_Succeeds()
    {
        var result = Create(Values() with { Description = new string('d', Community.DescriptionMaxLength) });

        result.IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Create_PortalTextTooLong_ReturnsPortalTextLength()
    {
        var result = Create(Values() with { PortalText = new string('p', Community.PortalTextMaxLength + 1) });

        result.Error.Should().Be(CommunityErrors.PortalTextLength);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("Pathology", "pathology")]
    [InlineData("  PATHO-basel-2  ", "patho-basel-2")]
    [InlineData("abc", "abc")]
    public void Create_ValidSlugInAnyCase_StoredLowerCase(string slug, string stored)
    {
        var result = Create(Values() with { Slug = slug });

        result.Value.Slug.Should().Be(stored);
    }

    // URL-safe: only a-z, 0-9 and single inner hyphens; anything a case mapping or a look-alike could slip in is refused.
    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("ab")]
    [InlineData("-patho")]
    [InlineData("patho-")]
    [InlineData("pat--ho")]
    [InlineData("pat ho")]
    [InlineData("pat/ho")]
    [InlineData("pat_ho")]
    [InlineData("pat.ho")]
    [InlineData("pathologié")]
    [InlineData("İstanbul")]
    [InlineData("ｐａｔｈｏ")]
    [InlineData("patho%2F")]
    public void Create_SlugNotUrlSafe_ReturnsInvalidSlug(string? slug)
    {
        var result = Create(Values() with { Slug = slug });

        result.Error.Should().Be(CommunityErrors.InvalidSlug);
    }

    [Fact(Timeout = 60_000)]
    public void Create_SlugTooLong_ReturnsInvalidSlug()
    {
        var result = Create(Values() with { Slug = new string('a', Community.SlugMaxLength + 1) });

        result.Error.Should().Be(CommunityErrors.InvalidSlug);
    }

    [Fact(Timeout = 60_000)]
    public void Edit_ChangedFields_RaisesOneEventWithOldAndNewOfEachChange()
    {
        var community = Create(Values()).Value;
        community.ClearDomainEvents();
        var edited = Community.Validate(Values() with { Name = "Dermatology", AcceptsRegistrations = true }).Value;

        community.Edit(edited, Now);

        community.DomainEvents.Should().ContainSingle().Which.Should().BeEquivalentTo(new CommunityEdited(
            community.Id,
            [new CommunityFieldChange("Name", "Pathology", "Dermatology"), new CommunityFieldChange("AcceptsRegistrations", "False", "True")],
            Now));
        community.Should().BeEquivalentTo(new { Name = "Dermatology", NormalizedName = "DERMATOLOGY", AcceptsRegistrations = true });
    }

    [Fact(Timeout = 60_000)]
    public void Edit_NothingChanged_NoEvent()
    {
        var community = Create(Values()).Value;
        community.ClearDomainEvents();

        community.Edit(Community.Validate(Values()).Value, Now);

        community.DomainEvents.Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void ClearDomainEvents_AfterCreate_RemovesEvents()
    {
        var community = Create(Values()).Value;

        community.ClearDomainEvents();

        community.DomainEvents.Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void Membership_RoleChanged_RaisesOldAndNewRoleOnce()
    {
        var membership = CommunityMembership.Add(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), CommunityRole.Member, Now);
        membership.ClearDomainEvents();

        membership.ChangeRole(CommunityRole.Admin, null, Now);
        membership.ChangeRole(CommunityRole.Admin, null, Now);

        membership.DomainEvents.Should().ContainSingle().Which.Should()
            .Be(new MemberRoleChanged(membership.CommunityId, membership.UserId, CommunityRole.Member, CommunityRole.Admin, Now));
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData(" ")]
    public void Terms_BlankText_ReturnsTextRequired(string? text)
    {
        var result = TermsVersion.Create(Guid.CreateVersion7(), null, 1, text, Now);

        result.Error.Should().Be(TermsErrors.TextRequired);
    }

    [Fact(Timeout = 60_000)]
    public void Terms_ScopeKey_GeneralOrTheCommunity()
    {
        var community = Guid.CreateVersion7();

        TermsVersion.Create(Guid.CreateVersion7(), null, 1, "General", Now).Value.ScopeKey.Should().Be(TermsVersion.GeneralScope);
        TermsVersion.Create(Guid.CreateVersion7(), community, 1, "Own", Now).Value.ScopeKey.Should().Be(community.ToString("N"));
    }

    [Fact(Timeout = 60_000)]
    public void Settings_DefaultCommunityChanged_RaisesOldAndNew()
    {
        var settings = SystemSettings.CreateDefaults();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        settings.SetDefaultCommunity(first, Now);
        settings.SetDefaultCommunity(second, Now);
        settings.SetDefaultCommunity(second, Now);

        settings.DomainEvents.Should().Equal(new DefaultCommunityChanged(null, first, Now), new DefaultCommunityChanged(first, second, Now));
    }

    private static CommunityValues Values() => new("Pathology", "Cases", "pathology", "Welcome", AcceptsRegistrations: false);

    private static Result<Community, Error> Create(CommunityValues values) => Community.Create(Guid.CreateVersion7(), values, Now);
}
