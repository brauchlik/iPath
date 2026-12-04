using iPath.Infrastructure.Development;

namespace iPath.Api.Tests.Admin;

// The seed services behind seed-demo and seed-dev, through the host on Sqlite only (the services are not provider
// specific; the colliding-unique-index fault these tests arm is also armed by CommunityApiTests and MailTests, which run on Postgres). Every test
// starts from its own empty database (a host per test), because "empty" and "seeded already" are what the tests are about.
public sealed partial class SeedServiceTests : IAsyncLifetime
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly DevelopmentSeedRequest _request = new(Mailpit.Recipient("seed"), TestAccounts.NewUserName("seed"), TestAccounts.Password, "ops-seed");

    private readonly SqliteApiFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _factory.InitializeAsync();

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();
}
