using iPath.Infrastructure.Persistence;
using Npgsql;

namespace iPath.Api.Tests.Host;

public sealed class PostgresGssEncryptionTests
{
    private const string Base = "Host=db;Database=ipath;Username=u;Password=p";

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", GssEncryptionMode.Disable)]
    [InlineData(";GSS Encryption Mode=Prefer", GssEncryptionMode.Prefer)]
    [InlineData(";GssEncryptionMode=Require", GssEncryptionMode.Require)]
    [InlineData(";GSS Encryption Mode=Disable", GssEncryptionMode.Disable)]
    public void WithoutGssEncryption_Setting_DisabledUnlessOperatorSetIt(string extra, GssEncryptionMode expected)
    {
        var result = new NpgsqlConnectionStringBuilder(DatabaseProviderOptions.WithoutGssEncryption(Base + extra));

        result.GssEncryptionMode.Should().Be(expected);
        result.Host.Should().Be("db");
        result.Password.Should().Be("p");
    }
}
