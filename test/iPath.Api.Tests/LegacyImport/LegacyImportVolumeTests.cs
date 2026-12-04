using iPath.Api.Tests.Infrastructure;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// As many synthetic users as the legacy database has (~6,800), imported twice: in batches, and a re-run that replaces
// them all. The wall-clock durations go to the test output for the report; no time limit is asserted. Postgres only and
// explicit: a plain test run skips it, and it builds its host inside the test so that skipping costs nothing; the recipe is in
// docs/testing.md. The real password work factor, because the run is meant to time what a real import costs.
[Collection(nameof(VolumeCollection))]
public sealed class PostgresLegacyImportVolumeTests(LegacyMySql legacy)
{
    public const int Users = 6_800;

    // The rows are only read.
    private static readonly SemaphoreSlim SourceLock = new(1, 1);
    private static string? _source;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Volume, Explicit = true)]
    public async Task Import_LegacySizedSource_ImportsAllInBatchesAndReRunChangesNothing()
    {
        await using var factory = new PostgresApiFactory { RealPasswordHashing = true };
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        var source = await SourceAsync();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var first = await factory.ImportLegacyAsync(source, Ct);
        var firstTime = watch.Elapsed;
        var second = await factory.ImportLegacyAsync(source, Ct);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{factory.Backend.Database.Provider}: {Users} users imported in {firstTime.TotalSeconds:F1} s, re-run in {(watch.Elapsed - firstTime).TotalSeconds:F1} s");
        first.Should().BeEquivalentTo(new { Imported = Users, Updated = 0 });
        second.Should().BeEquivalentTo(new { Imported = 0, Updated = 0, Unchanged = Users, Kept = 0 });
        (await factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.ImportedOn != null, Ct))).Should().Be(Users);
        (await factory.WithDbContextAsync(db => db.UserProfiles.CountAsync(Ct))).Should().BeGreaterThanOrEqualTo(Users);
    }

    private async Task<string> SourceAsync()
    {
        await SourceLock.WaitAsync(Ct);
        try
        {
            if (_source is null)
            {
                var rows = Enumerable.Range(0, Users)
                    .Select(i => LegacyAccounts.Row($"volume{i}") with { FirstName = $"Jürgen{i}", FamilyName = "Müller", Status = i % 10 == 0 ? 2 : 0 })
                    .ToArray();
                _source = await legacy.CreateDatabaseAsync(Ct, rows);
            }

            return _source;
        }
        finally
        {
            SourceLock.Release();
        }
    }
}

// The volume tests hash ~6,800 passwords on every core. Run in parallel with the rest, they starved Podman's port
// forwarding until MySQL connections were dropped ("Couldn't connect to server"); so they run alone, after the others.
[CollectionDefinition(nameof(VolumeCollection), DisableParallelization = true)]
public sealed class VolumeCollection;
