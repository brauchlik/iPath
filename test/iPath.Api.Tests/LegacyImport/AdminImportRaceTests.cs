using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// Fix 6 (the A4 lesson for re-runnable work): an admin command on an imported account while a re-run of the import is
// inside its transaction, about to update that account in place (I1; before: delete and insert). The admin's save waits
// for the import (Postgres: the locked rows; Sqlite: the write lock), then meets an account with a new concurrency stamp.
// It must end in an answer, never in a 500 from the concurrency stamp, and what it answers must be true.
public abstract class AdminImportRaceTests(ApiFactory factory, LegacyMySql legacy)
{
    private static readonly TimeSpan AdminReachesItsSave = TimeSpan.FromSeconds(2);

    private readonly ApiFactory _factory = Initialize(factory, legacy);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("add-member")]
    [InlineData("ban")]
    public async Task AdminCommand_WhileAReRunReplacesTheAccount_NoServerErrorAndTheAnswerHolds(string command)
    {
        var row = LegacyAccounts.Row("race");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        var (admin, _) = await _factory.SignedInClientAsync("raceadmin", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, "Race");
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET username = '{TestAccounts.NewUserName("raced")}'", Ct);
        Task<HttpResponseMessage>? adminCall = null;

        var report = await _factory.ImportLegacyAsync(connection, Ct, pause: async stage =>
        {
            if (stage == LegacyImportStage.InTransaction)
            {
                adminCall = command == "ban"
                    ? admin.PostAsJsonAsync($"/api/admin/users/{userId}/ban", new { reason = "Raced" }, Ct)
                    : admin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { userId }, Ct);
                await Task.WhenAny(adminCall, Task.Delay(AdminReachesItsSave, Ct));
            }
        });
        var response = await adminCall!.WaitAsync(TimeSpan.FromSeconds(90), Ct);

        report.Updated.Should().Be(1, "the account was refreshable when the re-run planned");
        // M1 (B1): the imported account awaits its takeover and cannot act, so the community add refuses it (409, never a 500 in the
        // race) and does not pin it; the ban of such an account stays allowed and pins it.
        response.StatusCode.Should().Be(
            command == "ban" ? HttpStatusCode.NoContent : HttpStatusCode.Conflict,
            await response.Content.ReadAsStringAsync(Ct));
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        after.Id.Should().Be(userId, "an updated account keeps its id");
        if (command == "ban")
        {
            after.KeepOnReimport.Should().BeTrue("the admin's command ran again on the updated account");
            after.Status.Should().Be(Domain.Accounts.AccountStatus.Banned);
        }
        else
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Community.UserCannotAct");
            after.KeepOnReimport.Should().BeFalse();
            (await _factory.MembershipAsync(community.Id, userId, Ct)).Should().BeNull();
        }
    }

    // S1 review M3: a profile save is a versioned write (ModifiedOn is its token). One that lands while a re-run is inside its transaction, about to
    // refresh that profile, must not make the run fail: it waits for the run (Postgres: the locked profile rows; Sqlite: the write lock) and then
    // gets a clean 409; the run's refresh stands.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ProfileSave_WhileAReRunRefreshesTheProfile_TheRunCompletesAndTheSaveGets409()
    {
        var row = LegacyAccounts.Row("profrace");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        var (admin, _) = await _factory.SignedInClientAsync("profraceadmin", Ct, Roles.Admin);
        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed')", Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1)); // the profile's token is a timestamp; the test clock stands still
        Task<HttpResponseMessage>? save = null;

        var report = await _factory.ImportLegacyAsync(connection, Ct, pause: async stage =>
        {
            if (stage == LegacyImportStage.InTransaction)
            {
                save = admin.PutProfileAsync($"/api/users/{userId}/profile", new { firstName = "Admin", familyName = "Edit" }, Ct);
                await Task.WhenAny(save, Task.Delay(AdminReachesItsSave, Ct));
            }
        });
        var response = await save!.WaitAsync(TimeSpan.FromSeconds(90), Ct);

        report.Updated.Should().Be(1, "the run refreshed the account's profile");
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == userId, Ct))).FirstName.Should().NotBe("Admin");
    }

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAdminImportRaceTests(SqliteApiFactory factory, LegacyMySql legacy)
    : AdminImportRaceTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAdminImportRaceTests(PostgresApiFactory factory, LegacyMySql legacy)
    : AdminImportRaceTests(factory, legacy), IClassFixture<PostgresApiFactory>;
