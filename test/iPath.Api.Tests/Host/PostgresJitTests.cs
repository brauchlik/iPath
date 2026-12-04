using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace iPath.Api.Tests.Host;

// NEW1: the app switches Postgres JIT off for its own sessions (the case list queries cost 1 to 2 s of JIT compile time at the
// volume of the real import) unless the operator set jit in the Options startup parameter.
public sealed class PostgresJitTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private const string Base = "Host=db;Database=ipath;Username=u;Password=p";

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, "-c jit=off")]
    [InlineData("", "-c jit=off")]
    [InlineData("-c search_path=app", "-c search_path=app -c jit=off")]
    [InlineData("-c application_name=my\\ app", "-c application_name=my\\ app -c jit=off")]
    [InlineData("-c search_path=jit_schema", "-c search_path=jit_schema -c jit=off")]
    [InlineData("-c jit=on", "-c jit=on")]
    [InlineData("-c search_path=app -c jit=on", "-c search_path=app -c jit=on")]
    [InlineData("--jit=on", "--jit=on")]
    public void WithoutJit_Options_AppendedUnlessJitIsSet(string? options, string expected)
    {
        var connectionString = options is null ? Base : $"{Base};Options={options}";

        var result = new NpgsqlConnectionStringBuilder(DatabaseProviderOptions.WithoutJit(connectionString));

        result.Options.Should().Be(expected);
        result.Host.Should().Be("db");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AppSession_Postgres_JitIsOff()
    {
        factory.SkipIfUnavailable();

        var jit = await factory.WithDbContextAsync(async db =>
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SHOW jit";
            await db.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            return (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        });

        jit.Should().Be("off");
    }
}
