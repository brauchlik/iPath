using iPath.Domain.Audit;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Cases;

// S1, rules Q1 to Q3 of the S1 report (project archive): the daily retention. Deleted drafts older than the setting are purged (drafts only),
// audit rows older than the setting are deleted (audit only). Break checks: purge a draft younger than the cutoff, or one that is not
// trashed, or a published case (the first three tests turn red); delete a young audit row or another table (the audit tests).
public abstract class RetentionTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DraftPurge_PurgesOnlyTrashedDraftsOlderThanTheRetention()
    {
        await SetRetentionAsync(draftDays: 30, eventLogDays: 365);
        var (group, owner) = await NewGroupAsync();
        var old = await TrashedAsync(group, owner, daysAgo: 40);
        var young = await TrashedAsync(group, owner, daysAgo: 10);
        var boundary = await TrashedAsync(group, owner, daysAgo: 30);
        var live = await _factory.CreateCaseAsync(group, owner, CaseState.Draft, Ct);
        var published = await _factory.CreateCaseAsync(group, owner, CaseState.Published, Ct);

        await RunAsync("DraftPurge");

        (await ExistingAsync(old, young, boundary, live.Id, published.Id)).Should().BeEquivalentTo([young, boundary, live.Id, published.Id], "only the trashed draft older than the cutoff goes; the cutoff itself stays");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "Purged" && e.ObjectId == old.ToString()).ToListAsync(Ct));
        audit.Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DraftPurge_ReadsTheDaysFromTheSettings()
    {
        await SetRetentionAsync(draftDays: 5, eventLogDays: 365);
        var (group, owner) = await NewGroupAsync();
        var oldEnough = await TrashedAsync(group, owner, daysAgo: 10);
        var tooYoung = await TrashedAsync(group, owner, daysAgo: 2);

        await RunAsync("DraftPurge");

        (await ExistingAsync(oldEnough, tooYoung)).Should().BeEquivalentTo([tooYoung]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DraftPurge_TakesTheImagesAndDocumentsOfTheDraftToo()
    {
        await SetRetentionAsync(draftDays: 30, eventLogDays: 365);
        var (group, owner) = await NewGroupAsync();
        var draft = await _factory.CreateCaseAsync(group, owner, CaseState.Draft, Ct);
        var image = await _factory.AddImageAsync(draft.Id, 0, "purge.png", "image/png", TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 8, 8), Ct);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == draft.Id).MoveToTrash(1, Now - TimeSpan.FromDays(60)), Ct);

        await RunAsync("DraftPurge");

        (await _factory.WithDbContextAsync(db => db.CaseImages.AnyAsync(i => i.Id == image.Id, Ct))).Should().BeFalse();
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.CaseId == draft.Id, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AuditRetention_DeletesOnlyAuditRowsOlderThanTheRetention()
    {
        await SetRetentionAsync(draftDays: 30, eventLogDays: 365);
        var (group, owner) = await NewGroupAsync();
        var kept = await _factory.CreateCaseAsync(group, owner, CaseState.Published, Ct);
        var old = await AuditAsync(daysAgo: 400);
        var young = await AuditAsync(daysAgo: 10);
        var boundary = await AuditAsync(daysAgo: 365);
        var casesBefore = await _factory.WithDbContextAsync(db => db.Cases.CountAsync(Ct));
        var usersBefore = await _factory.WithDbContextAsync(db => db.Users.CountAsync(Ct));

        await RunAsync("AuditRetention");

        var remaining = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => new[] { old, young, boundary }.Contains(e.Id)).Select(e => e.Id).ToListAsync(Ct));
        remaining.Should().BeEquivalentTo([young, boundary]);
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(Ct))).Should().Be(casesBefore);
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(Ct))).Should().Be(usersBefore);
        (await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.Id == kept.Id, Ct))).Should().BeTrue();
    }

    // The reveal of a blind case's opinions is read back as state (Comments.RevealedAsync): retention keeps it however old it is.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AuditRetention_KeepsTheRevealOfBlindOpinions_ItIsStateNotOnlyHistory()
    {
        await SetRetentionAsync(draftDays: 30, eventLogDays: 20);
        var reveal = Guid.CreateVersion7();
        var other = await AuditAsync(daysAgo: 400);
        await _factory.SaveAsync(db => db.Set<AuditLogEntry>().Add(new AuditLogEntry(reveal, Now - TimeSpan.FromDays(400), "system", "HiddenOpinionsRevealed", "Case", reveal.ToString(), "{}")), Ct);

        await RunAsync("AuditRetention");

        (await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Id == reveal || e.Id == other).Select(e => e.Id).ToListAsync(Ct))).Should().BeEquivalentTo([reveal]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AuditRetention_ReadsTheDaysFromTheSettings()
    {
        await SetRetentionAsync(draftDays: 30, eventLogDays: 20);
        var old = await AuditAsync(daysAgo: 30);
        var young = await AuditAsync(daysAgo: 5);

        await RunAsync("AuditRetention");

        (await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Id == old || e.Id == young).Select(e => e.Id).ToListAsync(Ct))).Should().BeEquivalentTo([young]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Cleanups_WithoutASettingsRow_UseTheDefaults()
    {
        await _factory.SaveAsync(db => db.SystemSettings.RemoveRange(db.SystemSettings), Ct);
        var (group, owner) = await NewGroupAsync();
        var old = await TrashedAsync(group, owner, daysAgo: 31);
        var young = await TrashedAsync(group, owner, daysAgo: 29);
        var oldAudit = await AuditAsync(daysAgo: 366);
        var youngAudit = await AuditAsync(daysAgo: 364);

        await RunAsync("DraftPurge");
        await RunAsync("AuditRetention");

        (await ExistingAsync(old, young)).Should().BeEquivalentTo([young]);
        (await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Id == oldAudit || e.Id == youngAudit).Select(e => e.Id).ToListAsync(Ct))).Should().BeEquivalentTo([youngAudit]);
    }

    private async Task<(Guid Group, Guid Owner)> NewGroupAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Retention");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (_, owner) = await _factory.SignedInClientAsync("retention", Ct);
        return (group.Id, owner.Id);
    }

    private async Task<Guid> TrashedAsync(Guid group, Guid owner, int daysAgo)
    {
        var draft = await _factory.CreateCaseAsync(group, owner, CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == draft.Id).MoveToTrash(0, Now - TimeSpan.FromDays(daysAgo)), Ct);
        return draft.Id;
    }

    private async Task<Guid> AuditAsync(int daysAgo)
    {
        var id = Guid.CreateVersion7();
        await _factory.SaveAsync(db => db.Set<AuditLogEntry>().Add(new AuditLogEntry(id, Now - TimeSpan.FromDays(daysAgo), "system", "RetentionTest", "RetentionTest", id.ToString(), "{}")), Ct);
        return id;
    }

    private Task SetRetentionAsync(int draftDays, int eventLogDays) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { DraftRetentionDays = draftDays, EventLogRetentionDays = eventLogDays }, Now);
        },
        Ct);

    private Task<List<Guid>> ExistingAsync(params Guid[] ids) =>
        _factory.WithDbContextAsync(db => db.Cases.Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(Ct));

    private async Task RunAsync(string name)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var cleanup = scope.ServiceProvider.GetServices<IDailyCleanup>().Single(c => c.Name == name);
        await cleanup.RunAsync(scope.ServiceProvider, Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteRetentionTests(SqliteApiFactory factory) : RetentionTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresRetentionTests(PostgresApiFactory factory) : RetentionTests(factory), IClassFixture<PostgresApiFactory>;
