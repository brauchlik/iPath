using System.Net;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using JasperFx.CodeGeneration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;
using Wolverine.Runtime;

namespace iPath.Api.Tests.Conventions;

public sealed record GuardProbe(string Name);

// Breaks "no failure Result after the first mutation" on purpose: it inserts, then fails. The transaction policy's
// guard must discard the insert, so nothing is committed.
public static class GuardProbeHandler
{
    public static Result<Guid, Error> Handle(GuardProbe probe, IAppDbContext db, IOperationClock clock)
    {
        db.Communities.Add(Community.Create(Guid.CreateVersion7(clock.UtcNow), TestCommunities.Values(probe.Name), clock.UtcNow).Value);
        return Error.Conflict("Probe.Failed", "The probe fails after its mutation.");
    }
}

// The probe handler lives in the test assembly, so it has no committed generated code: this host runs in the
// Development environment, where Wolverine generates the code at startup from the same policies.
public abstract class ResultGuardTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommandReturnsFailureAfterMutating_NothingCommitted()
    {
        factory.SkipIfUnavailable();
        factory.Services.GetRequiredService<IWolverineRuntime>().Options.CodeGeneration.TypeLoadMode
            .Should().Be(TypeLoadMode.Dynamic, "the probe handler has no committed code");
        var name = $"Probe {Guid.NewGuid():N}";

        var result = await factory.InvokeAsync<Result<Guid, Error>>(new GuardProbe(name), Ct);

        result.Error.Code.Should().Be("Probe.Failed");
        (await factory.WithDbContextAsync(db => db.Communities.CountAsync(c => c.Name == name, Ct))).Should().Be(0);
        (await factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.Payload.Contains(name), Ct))).Should().Be(0);
    }

    // This host runs in Development, the one environment that serves the OpenAPI document.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenApi_InDevelopment_ServesDocumentAnonymously()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateBrowser();

        var response = await client.GetAsync("/openapi/v1.json", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("/api/communities/{id}").And.Contain("/api/account/login");
    }
}

public abstract class DynamicCodeApiFactory(TestDatabase database) : ApiFactory(new TestBackend(database), ownsBackend: true)
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Development");
        builder.ConfigureServices(services =>
            services.ConfigureWolverine(opts => opts.Discovery.IncludeAssembly(typeof(GuardProbe).Assembly)));
    }
}

public sealed class SqliteDynamicCodeApiFactory() : DynamicCodeApiFactory(new SqliteTestDatabase());

public sealed class PostgresDynamicCodeApiFactory() : DynamicCodeApiFactory(new PostgresTestDatabase());

public sealed class SqliteResultGuardTests(SqliteDynamicCodeApiFactory factory)
    : ResultGuardTests(factory), IClassFixture<SqliteDynamicCodeApiFactory>;

public sealed class PostgresResultGuardTests(PostgresDynamicCodeApiFactory factory)
    : ResultGuardTests(factory), IClassFixture<PostgresDynamicCodeApiFactory>;
