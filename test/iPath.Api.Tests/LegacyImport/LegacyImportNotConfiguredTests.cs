using System.Net;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;

namespace iPath.Api.Tests.LegacyImport;

// Without ConnectionStrings:LegacyIPath the list and the start say so; the runs list still works.
public abstract class LegacyImportNotConfiguredTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("GET", "/api/dev/legacy-import/groups")]
    [InlineData("POST", "/api/dev/legacy-import/groups/42/import")]
    public async Task Call_NoLegacyConnectionString_409NotConfigured(string method, string url)
    {
        var (client, _) = await _factory.SignedInClientAsync("devadmin", Ct, Roles.Developer, Roles.Admin);

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("LegacyImport.NotConfigured");
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteLegacyImportNotConfiguredTests(SqliteApiFactory factory) : LegacyImportNotConfiguredTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLegacyImportNotConfiguredTests(PostgresApiFactory factory) : LegacyImportNotConfiguredTests(factory), IClassFixture<PostgresApiFactory>;
