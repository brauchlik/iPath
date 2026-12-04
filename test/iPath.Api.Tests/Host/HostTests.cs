using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using JasperFx.CodeGeneration;
using JasperFx.CodeGeneration.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.Configuration;
using Wolverine.Persistence.Durability;
using Wolverine.Runtime;
using Wolverine.Runtime.Routing;

namespace iPath.Api.Tests.Host;

public abstract class HostTests(ApiFactory factory)
{
    private readonly HttpClient _client = InitializeClient(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Health_Get_Returns200Healthy()
    {
        var response = await _client.GetAsync("/health", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(Ct))!["status"].Should().Be("Healthy");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenApi_OutsideDevelopment_NotServed()
    {
        var (client, _) = await factory.SignedInClientAsync("openapi", Ct);

        var response = await client.GetAsync("/openapi/v1.json", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // The fallback policy covers requests that match no endpoint too, so an anonymous caller cannot probe for routes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UnknownRoute_Anonymous_Returns401Problem()
    {
        var response = await _client.GetAsync("/api/does-not-exist", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UnknownRoute_SignedIn_Returns404Problem()
    {
        var (client, _) = await factory.SignedInClientAsync("unknown", Ct);

        var response = await client.GetAsync("/api/does-not-exist", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    // Everything needs a login (the fallback policy); these, and only these, are open. A new anonymous endpoint must be
    // added here on purpose.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Endpoints_AllowingAnonymous_AreExactlyTheAllowList()
    {
        var anonymous = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"])} {e.RoutePattern.RawText}")
            .ToList();

        anonymous.Should().BeEquivalentTo(iPath.Api.Tests.Admin.AuthorizationMatrix.Anonymous);
    }

    // Fix 7 (A5 review): every mapped endpoint is in the authorization matrix, or pinned as anonymous or self-service;
    // and every matrix row names an endpoint that exists.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Endpoints_Mapped_AreExactlyTheMatrixAndThePinnedOnes()
    {
        var mapped = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"])} {e.RoutePattern.RawText}")
            .ToList();
        var matrix = iPath.Api.Tests.Admin.AuthorizationMatrix.Endpoints.Keys.Select(k => iPath.Api.Tests.Admin.AuthorizationMatrix.MappedAs[k]);

        mapped.Should().OnlyHaveUniqueItems();
        mapped.Should().BeEquivalentTo(matrix
            .Concat(iPath.Api.Tests.Admin.AuthorizationMatrix.Anonymous)
            .Concat(iPath.Api.Tests.Admin.AuthorizationMatrix.SelfService)
            .Distinct());
        iPath.Api.Tests.Admin.AuthorizationMatrix.MappedAs.Keys.Should().BeEquivalentTo(iPath.Api.Tests.Admin.AuthorizationMatrix.Endpoints.Keys);
    }

    // A6: the terms gate exempts exactly these endpoints; a new endpoint is gated unless it is added here on purpose.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Endpoints_AllowedBeforeTerms_AreExactlyTheAllowList()
    {
        var exempt = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<iPath.Api.Security.TermsGateExempt>() is not null)
            .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"])} {e.RoutePattern.RawText}")
            .ToList();

        exempt.Should().BeEquivalentTo(iPath.Api.Tests.Admin.AuthorizationMatrix.AllowedBeforeTerms);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Authorization_FallbackPolicy_RequiresAnAuthenticatedUser()
    {
        var options = factory.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;

        options.FallbackPolicy.Should().NotBeNull();
        options.FallbackPolicy!.Requirements.Should().ContainSingle().Which.Should().BeOfType<DenyAnonymousAuthorizationRequirement>();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Wolverine_OutsideDevelopment_UsesPreGeneratedCode()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();

        runtime.Options.CodeGeneration.TypeLoadMode.Should().Be(TypeLoadMode.Static);
    }

    // Wolverine is the mediator only: no message store, so it creates no tables, and no endpoint of ours is durable.
    // Wolverine always declares its own local queues "durable" and "scheduled" as durable (role System); with the
    // null message store nothing is persisted for them either.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Wolverine_Configured_HasNoMessageStoreAndNoDurableEndpoint()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();

        runtime.Storage.Should().BeOfType<NullMessageStore>();
        runtime.Options.Transports.AllEndpoints()
            .Should().NotContain(e => e.Role == EndpointRole.Application && e.Mode == EndpointMode.Durable);
    }

    // There is no store behind a durable endpoint, so no message type may be routed to one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Routing_HandledMessageTypes_NeverRouteToADurableEndpoint()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var messageTypes = typeof(iPath.Application.Communities.CreateCommunity).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: true, IsSealed: true } && t.Name.EndsWith("Handler", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods().Where(m => m.Name is "Handle" or "HandleAsync"))
            .Select(m => m.GetParameters()[0].ParameterType)
            .ToList();

        var durableRoutes = messageTypes
            .SelectMany(t => runtime.RoutingFor(t).Routes.OfType<MessageRoute>().Select(r => (Type: t, r.Uri)))
            .Where(r => runtime.Endpoints.EndpointFor(r.Uri)?.Mode == EndpointMode.Durable)
            .ToList();

        messageTypes.Should().NotBeEmpty();
        durableRoutes.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Database_AfterStartup_HasOnlyTheTablesOfTheEfModel()
    {
        var (tables, expected) = await factory.WithDbContextAsync(async db =>
            (await ListTablesAsync(db), ExpectedTables(db)));

        tables.Should().BeEquivalentTo(expected);
        tables.Should().NotContain(t => t.Contains("wolverine", StringComparison.OrdinalIgnoreCase));
    }

    // Static mode loads the committed classes even when the configuration would now generate different code
    // (a removed policy, a changed middleware). Regenerating from the running configuration and comparing
    // catches that drift. Fix: see docs/codegen.md.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void GeneratedCode_MatchesCommittedFiles()
    {
        var committedRoot = RepositoryPaths.GeneratedCode;
        var regeneratedRoot = Path.Combine(Path.GetTempPath(), $"ipath-codegen-{Guid.NewGuid():N}");
        try
        {
            WriteGeneratedCode(regeneratedRoot);

            var committed = ReadTree(committedRoot);
            var regenerated = ReadTree(regeneratedRoot);
            regenerated.Keys.Should().BeEquivalentTo(committed.Keys, "the set of generated files must match");
            var stale = regenerated.Where(f => committed[f.Key] != f.Value).Select(f => f.Key).ToList();
            // The file name and the first differing line of each stale file (cut to 200 characters), so a failure leaves its own evidence.
            var evidence = string.Join("; ", stale.Select(name => $"{name}: {FirstDifference(committed[name], regenerated[name])}"));
            stale.Should().BeEmpty("the committed generated code must match the configuration; run 'codegen write'. First difference per file: {0}", evidence);
        }
        finally
        {
            if (Directory.Exists(regeneratedRoot))
            {
                Directory.Delete(regeneratedRoot, recursive: true);
            }
        }
    }

    private void WriteGeneratedCode(string outputRoot)
    {
        var collections = factory.Services.GetServices<ICodeFileCollection>().ToArray();
        var builder = new DynamicCodeBuilder(factory.Services, collections)
        {
            ServiceVariableSource = factory.Services.GetService<IServiceVariableSource>(),
        };

        var originalPaths = collections.Select(c => c.Rules.GeneratedCodeOutputPath).ToArray();
        try
        {
            foreach (var collection in collections)
            {
                collection.Rules.GeneratedCodeOutputPath = outputRoot;
            }

            builder.WriteGeneratedCode(_ => { });
        }
        finally
        {
            for (var i = 0; i < collections.Length; i++)
            {
                collections[i].Rules.GeneratedCodeOutputPath = originalPaths[i];
            }
        }
    }

    // EF Core's history table, and on SQLite its migration lock table (EF Core 10).
    private static List<string> ExpectedTables(AppDbContext db)
    {
        var tables = db.Model.GetEntityTypes().Select(e => e.GetTableName()!).Append("__EFMigrationsHistory").ToList();
        if (db.Database.IsSqlite())
        {
            tables.Add("__EFMigrationsLock");
        }

        return tables;
    }

    // Every table in the database, in any schema except the system ones, so a table in a "wolverine" schema counts too.
    private static Task<List<string>> ListTablesAsync(AppDbContext db) => db.Database.IsSqlite()
        ? db.Database.SqlQueryRaw<string>(
                "SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'")
            .ToListAsync(Ct)
        : db.Database.SqlQueryRaw<string>(
                "SELECT CASE WHEN table_schema = 'public' THEN table_name ELSE table_schema || '.' || table_name END AS \"Value\" "
                + "FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema')")
            .ToListAsync(Ct);

    private static string FirstDifference(string committed, string regenerated)
    {
        var left = committed.Split('\n');
        var right = regenerated.Split('\n');
        for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            var a = i < left.Length ? left[i] : "<end of file>";
            var b = i < right.Length ? right[i] : "<end of file>";
            if (a != b)
            {
                return $"line {i + 1}, committed '{Cut(a)}' but regenerated '{Cut(b)}'";
            }
        }

        return "no differing line";
    }

    private static string Cut(string line) => line.Length <= 200 ? line.Trim() : line.Trim()[..200] + "...";

    private static Dictionary<string, string> ReadTree(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).ToDictionary(
            f => Path.GetRelativePath(root, f).Replace('\\', '/'),
            f => File.ReadAllText(f).ReplaceLineEndings("\n").TrimEnd());

    private static HttpClient InitializeClient(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        return factory.CreateClient();
    }
}

public sealed class SqliteHostTests(SqliteApiFactory factory) : HostTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresHostTests(PostgresApiFactory factory) : HostTests(factory), IClassFixture<PostgresApiFactory>;
