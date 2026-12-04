using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Domain.Tests.Cases;

// OW1, the old system wins: Case.Reimport writes the legacy values whether or not the case was edited here.
public sealed class CaseReimportTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly CaseValues Legacy = new("Legacy title", "S-1", "Legacy text", DescriptionFormat.Plain, null, null);

    private static Case Imported() =>
        Case.Import(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Legacy, LegacyCaseFields.None, CaseState.Published, Now, 7, Now).Value;

    [Fact(Timeout = 30_000)]
    public void Reimport_SameValues_IsUnchangedAndWritesNothing()
    {
        var @case = Imported();

        var changed = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(1));

        (changed.Value, @case.ImportedOn).Should().Be((ReimportChange.Unchanged, Now));
    }

    // NEW1: "new" counts from PublishedOn, and an imported case is published when it was entered.
    [Fact(Timeout = 30_000)]
    public void Reimport_LegacyEntryDateChanged_PublishedOnFollowsIt()
    {
        var @case = Imported();
        var entered = Now.AddDays(-400);

        var changed = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, entered, Now.AddDays(1));

        changed.Value.Should().Be(ReimportChange.Updated);
        (@case.EnteredOn, @case.PublishedOn).Should().Be((entered, (DateTimeOffset?)entered));
    }

    // A legacy case without an entry date was imported with the run's time; the next run must not move it (it would be new again).
    [Fact(Timeout = 30_000)]
    public void Reimport_LegacyHasNoEntryDate_KeepsTheStoredDatesAndIsUnchanged()
    {
        var @case = Imported();

        var changed = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, null, Now.AddDays(40));

        (changed.Value, @case.EnteredOn, @case.PublishedOn).Should().Be((ReimportChange.Unchanged, Now, (DateTimeOffset?)Now));
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_PublishedOnDiffersFromEnteredOn_HealsOnceThenIsUnchanged()
    {
        var values = new CaseValues("Legacy title", "S-1", "Legacy text", DescriptionFormat.Plain, null, null);
        var @case = Case.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), values, Now, 7, Now).Value;
        @case.Publish(Now.AddDays(5));

        var first = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(6));
        var second = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(7));

        (first.Value, second.Value, @case.PublishedOn).Should().Be((ReimportChange.Updated, ReimportChange.Unchanged, (DateTimeOffset?)Now));
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_EditedHere_LegacyValuesWinAndCaseTypeAndBodySiteStay()
    {
        var @case = Imported();
        @case.Edit("My title", "S-9", "Biopsy", "My text", Now);
        @case.SetBodySite("C44.6", Now);

        var changed = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(1));

        changed.Value.Should().Be(ReimportChange.Updated);
        @case.Should().BeEquivalentTo(new
        {
            Title = "Legacy title",
            AccessionNo = "S-1",
            Description = "Legacy text",
            CaseType = "Biopsy",
            BodySiteCode = "C44.6",
            ImportedOn = (DateTimeOffset?)Now.AddDays(1),
        });
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_OnlyCaseTypeDiffers_IsUnchanged()
    {
        var @case = Imported();
        @case.Edit("Legacy title", "S-1", "Biopsy", "Legacy text", Now);

        var changed = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(1));

        (changed.Value, @case.CaseType).Should().Be((ReimportChange.Unchanged, "Biopsy"));
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_OwnerBlindFlagAndStateChangedHere_LegacyWins()
    {
        var @case = Imported();
        var legacyOwner = @case.OwnerId;
        @case.Unpublish(Now);

        var changed = @case.Reimport(legacyOwner, Legacy, new LegacyCaseFields(null, true, false), CaseState.Published, Now, Now.AddDays(1));

        changed.Value.Should().Be(ReimportChange.Updated);
        @case.Should().BeEquivalentTo(new { OwnerId = legacyOwner, State = CaseState.Published, CommentsHiddenUntilOwnComment = true });
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_BlindFlagOnWithNativeComments_StaysOnAndLegacyTrueStillApplies()
    {
        var @case = Imported();
        @case.Reimport(@case.OwnerId, Legacy, new LegacyCaseFields(null, true, false), CaseState.Published, Now, Now.AddDays(1));

        var kept = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(2), hasNativeComments: true);
        var off = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(3));

        (kept.Value, off.Value, @case.CommentsHiddenUntilOwnComment).Should().Be((ReimportChange.Unchanged, ReimportChange.Updated, false));
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_RemovedHere_IsRestored()
    {
        var @case = Imported();
        @case.Remove("Removed in iPath", Now);

        var changed = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(1));

        changed.Value.Should().Be(ReimportChange.Restored);
        @case.Should().BeEquivalentTo(new { State = CaseState.Published, RemovalReason = (string?)null });
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_RemovedByAnEarlierImport_IsUpdatedNotRestored()
    {
        var @case = Imported();
        @case.RemoveDeletedInLegacy(Now);

        var changed = @case.Reimport(@case.OwnerId, Legacy, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(1));

        (changed.Value, @case.State).Should().Be((ReimportChange.Updated, CaseState.Published));
    }
}
