using iPath.Api.Tests.Infrastructure;
using iPath.Application.LegacyImport;
using iPath.Domain.Jobs;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// SYNCIMP1: what the import removes or hides in a case moves the case's ModifiedOn (the phone's sync reads it) without
// Version and without making the case look changed here; and no batch commits later than the sync overlap allows.
public abstract partial class LegacyGroupImportTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(LegacyContentMapping.ObjectDeleted)]
    [InlineData(LegacyContentMapping.ObjectHidden)]
    public async Task Import_ImageGoneInLegacy_TouchesTheCaseOnceAndALaterRunIsUnchanged(int goneStatus)
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var (kept, gone) = (LegacyMySql.NextId(), LegacyMySql.NextId());
        await _content.AddObjectAsync(kept, "image", group, @case, owner, LegacyContent.ImageData("k.jpg", "image/jpeg"), Ct);
        await _content.AddObjectAsync(gone, "image", group, @case, owner, LegacyContent.ImageData("g.jpg", "image/jpeg"), Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var first = await CaseAsync(@case);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {goneStatus} WHERE id = {gone}", Ct);

        await ImportAsync(client, group);

        var second = await CaseAsync(@case);
        second.ModifiedOn.Should().BeAfter(first.ModifiedOn);
        second.ModifiedOn.Should().Be(second.ImportedOn);
        second.ChangedSinceImport.Should().BeFalse();
        second.Version.Should().Be(first.Version);
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.Where(d => d.CaseId == second.Id).Select(d => d.LegacyId).ToListAsync(Ct))).Should().Equal(kept);

        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var third = await ImportAsync(client, group);

        third.Counts.Should().Contain(c => c.Kind == "Case" && c.Outcome == LegacyRowOutcome.Unchanged);
        third.Counts.Should().NotContain(c => c.Reason == LegacyImportReasons.ChangedHere);
        (await CaseAsync(@case)).ModifiedOn.Should().Be(second.ModifiedOn);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageGoneInLegacyOfACaseEditedHere_MovesModifiedOnWithoutVersion()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var gone = LegacyMySql.NextId();
        await _content.AddObjectAsync(gone, "image", group, @case, owner, LegacyContent.ImageData("g.jpg", "image/jpeg"), Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.LegacyId == @case).Edit("My own title", null, "Biopsy", null, _factory.Time.GetUtcNow()), Ct);
        var edited = await CaseAsync(@case);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {gone}", Ct);
        await ImportAsync(client, group);

        var after = await CaseAsync(@case);
        after.ModifiedOn.Should().BeAfter(edited.ModifiedOn);
        after.Version.Should().Be(edited.Version, "the import does not take Version for the removal");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_BatchOpenLongerThanTheOverlapAllows_RollsBackAndRunsOnceMoreInPlaceWithAFreshStamp()
    {
        var (group, @case, _) = await SmallGroupAsync();
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        var started = _factory.Time.GetUtcNow();
        var advanced = 0;
        hooks.BeforeSave = (phase, _) =>
        {
            if (phase == LegacyImportPhase.Cases && Interlocked.Increment(ref advanced) == 1)
            {
                _factory.Time.Advance(TimeSpan.FromSeconds(301));
            }

            return Task.CompletedTask;
        };
        var client = await DeveloperAdminAsync();
        try
        {
            var run = await StartAsync(client, group);
            var details = await WaitForRunAsync(client, run);

            details.Run.State.Should().Be(LegacyImportRunState.Succeeded, details.Run.LastError);
            advanced.Should().BeGreaterThan(1, "the refused batch ran again");
        }
        finally
        {
            hooks.BeforeSave = null;
        }

        var row = await CaseAsync(@case);
        row.ModifiedOn.Should().BeOnOrAfter(started.AddSeconds(301));
        row.ModifiedOn.Should().Be(row.ImportedOn);
    }
}
