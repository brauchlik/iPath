using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.UploadLinks;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.UploadLinks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace iPath.Api.Tests.UploadLinks;

// UPLINK1, what depends on the clock (a fixture of its own, so moving the clock and the wrong-ticket count touch no other test): the lifetime and the exact expiry instant, "last used" written at most
// every five minutes, and the throttle of wrong tickets by address.
public sealed class UploadLinkTimeTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_LivesTheConfiguredHours_RefusedFromExactlyTheExpiryInstant_LastUsedWrittenEveryFiveMinutes()
    {
        var (owner, caseId) = await SceneAsync("link-time");
        var response = await owner.PostAsync($"/api/cases/{caseId}/upload-links", null, Ct);
        var created = (await response.Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
        var createdAt = _factory.Time.GetUtcNow();
        created.ExpiresOn.Should().Be(createdAt.AddHours(24));
        using var link = _factory.CreateTokenClient(created.Ticket);

        (await link.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LastUsedAsync(created.Id)).Should().Be(createdAt);
        _factory.Time.Advance(TimeSpan.FromMinutes(4));
        (await link.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LastUsedAsync(created.Id)).Should().Be(createdAt, "written at most every five minutes");
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        (await link.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LastUsedAsync(created.Id)).Should().Be(createdAt.AddMinutes(5));

        _factory.Time.SetUtcNow(created.ExpiresOn - TimeSpan.FromSeconds(1));
        (await link.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "one second before");
        _factory.Time.SetUtcNow(created.ExpiresOn);
        await AccountTests.AssertProblemAsync(await link.GetAsync("/api/upload-link/self", Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");
        (await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "UploadLink" && e.Action == "Refused").Select(e => e.Payload).ToListAsync(Ct)))
            .Should().ContainSingle(p => p.Contains("Expired"));
    }

    // A wrong ticket is refused, and after the permitted number of refused tickets an address is slowed down before the database is asked (the same count as for wrong API tokens, its own counter).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WrongTickets_AreRefused_ThenThrottledByAddress_AValidTicketFromTheSameAddressIsThrottledToo()
    {
        var (owner, caseId) = await SceneAsync("link-guess");
        var created = (await (await owner.PostAsync($"/api/cases/{caseId}/upload-links", null, Ct)).Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
        using var guesser = _factory.CreateTokenClient("ipu_not-a-ticket-at-all-0123456789012345678901");
        HttpStatusCode last = default;
        var refused = 0;
        for (var attempt = 0; attempt < 40 && last != HttpStatusCode.TooManyRequests; attempt++)
        {
            var answer = await guesser.GetAsync("/api/upload-link/self", Ct);
            last = answer.StatusCode;
            if (last == HttpStatusCode.Unauthorized)
            {
                refused++;
                await AccountTests.AssertProblemAsync(answer, HttpStatusCode.Unauthorized, "UploadLink.Refused");
                answer.Headers.WwwAuthenticate.Should().ContainSingle(h => h.Scheme == "Bearer");
            }
            else
            {
                answer.Headers.RetryAfter.Should().NotBeNull();
            }
        }

        last.Should().Be(HttpStatusCode.TooManyRequests);
        refused.Should().BeInRange(1, 40);
        using var valid = _factory.CreateTokenClient(created.Ticket);
        (await valid.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the throttle is by address and runs before the database is asked");
        _factory.Time.Advance(TimeSpan.FromMinutes(11));
        (await valid.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the window passed");
    }

    private Task<DateTimeOffset?> LastUsedAsync(Guid id) =>
        _factory.WithDbContextAsync(db => db.UploadLinks.AsNoTracking().Where(l => l.Id == id).Select(l => l.LastUsedOn).SingleAsync(Ct));

    private async Task<(HttpClient Owner, Guid CaseId)> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix);
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, account) = await _factory.SignedInClientAsync(prefix, Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        return (owner, @case.Id);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

// The lifetime setting needs no host: the default, the cap at 168 hours with one warning, and a value below one hour stops the start.
public sealed class UploadLinkSettingsTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Lifetime_DefaultsTo24Hours_IsCappedAt168WithOneWarning_AndBelowOneStopsTheStart()
    {
        UploadLinkConfiguration.FromConfiguration(new ConfigurationBuilder().Build()).LifetimeHours.Should().Be(24);
        UploadLinkConfiguration.FromConfiguration(Configured("72")).LifetimeHours.Should().Be(72);

        var capped = UploadLinkConfiguration.FromConfiguration(Configured("500"));
        var logger = new RecordingLogger();
        capped.WarnIfCapped(logger);
        UploadLinkConfiguration.FromConfiguration(Configured("168")).WarnIfCapped(logger);

        capped.LifetimeHours.Should().Be(168);
        capped.Lifetime.Should().Be(TimeSpan.FromHours(168));
        logger.Warnings.Should().Be(1);
        FluentActions.Invoking(() => UploadLinkConfiguration.FromConfiguration(Configured("0"))).Should().Throw<InvalidOperationException>().WithMessage("*Uploads:LinkLifetimeHours*");
        FluentActions.Invoking(() => UploadLinkConfiguration.FromConfiguration(Configured("-3"))).Should().Throw<InvalidOperationException>().WithMessage("*Uploads:LinkLifetimeHours*");
        FluentActions.Invoking(() => UploadLinkConfiguration.FromConfiguration(Configured("a day"))).Should().Throw<InvalidOperationException>();
    }

    // The watched upload body: asked every so many bytes or seconds, and a "no" ends the read; the day's quota gives refused bytes back, never below nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WatchedBody_StopsWhenTheLinkEnds_AndTheLedgerGivesBytesBack()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var asked = 0;
        var valid = true;
        await using var watched = new LinkWatchStream(new MemoryStream(new byte[100]), _ => Task.FromResult(valid && ++asked > 0), 40, TimeSpan.FromSeconds(30), time);
        var buffer = new byte[10];

        for (var i = 0; i < 3; i++)
        {
            (await watched.ReadAsync(buffer, TestContext.Current.CancellationToken)).Should().Be(10);
        }

        asked.Should().Be(0, "30 bytes: not yet");
        (await watched.ReadAsync(buffer, TestContext.Current.CancellationToken)).Should().Be(10);
        asked.Should().Be(1, "40 bytes");
        valid = false;
        time.Advance(TimeSpan.FromSeconds(31));
        await FluentActions.Awaiting(() => watched.ReadAsync(buffer, TestContext.Current.CancellationToken).AsTask()).Should().ThrowAsync<UploadLinkEndedException>("the time passed, the link is gone");

        var ledger = new iPath.Application.Files.UploadLedger(time);
        var user = Guid.NewGuid();
        ledger.Add(user, 500);
        ledger.Refund(user, 200);
        ledger.Today(user).Should().Be(300);
        ledger.Refund(user, 1000);
        ledger.Today(user).Should().Be(0);
    }

    private static IConfiguration Configured(string hours) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [UploadLinkSettings.LifetimeKey] = hours }).Build();

    private sealed class RecordingLogger : ILogger
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }
}
