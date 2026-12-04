using System.Globalization;
using System.Text;
using Docker.DotNet;
using DotNet.Testcontainers.Builders;
using iPath.Application.Accounts;
using MySqlConnector;
using Testcontainers.MySql;

[assembly: AssemblyFixture(typeof(iPath.Api.Tests.Infrastructure.LegacyMySql))]

namespace iPath.Api.Tests.Infrastructure;

// A synthetic row of the legacy person table; never real data. Password is the plain password, stored as its unsalted
// MD5 hex like the PHP iPath did (or StoredPassword as given). Status, Deleted, DenyAccess as in the legacy columns.
// NoAccess: no row in group_member (else one in SyntheticAccessGroup).
public sealed record LegacyRow(
    int Id,
    string Email,
    string UserName,
    string Password,
    int Status = 0,
    int? Deleted = null,
    string? FirstName = "Legacy",
    string? FamilyName = "User",
    string? City = null,
    bool DenyAccess = false,
    string? DenyReason = null,
    string? StoredPassword = null,
    bool StoredWithoutDoubleEncoding = false,
    string? DenyValue = null,
    string? Institute = null,
    string? Phone = null,
    string? Street = null,
    string? Zip = null,
    string? Country = null,
    string? Specialisation = null,
    string? Title = null,
    string? Subspecialisation = null,
    string? Qualification = null,
    string? Position = null,
    bool NoAccess = false);

// One MySQL 5.7 server for the whole test assembly (as the legacy server: latin1 by default, the person table utf8).
// Every test creates its own database in it, so tests never see each other's rows.
public sealed class LegacyMySql : IAsyncLifetime
{
    public const string Image = "mysql:5.7";

    // The real person table's definition (SHOW CREATE TABLE on the legacy database).
    private const string PersonTable = """
        CREATE TABLE `person` (
          `id` int(11) NOT NULL DEFAULT '0',
          `email` varchar(64) DEFAULT NULL,
          `username` varchar(64) DEFAULT NULL,
          `password` varchar(64) DEFAULT NULL,
          `confirmed` int(11) DEFAULT NULL,
          `status` int(11) DEFAULT NULL,
          `creator` int(11) DEFAULT NULL,
          `language` varchar(4) DEFAULT NULL,
          `entered` datetime DEFAULT NULL,
          `modified` datetime DEFAULT NULL,
          `lastemail` datetime DEFAULT NULL,
          `data` longtext,
          `info` longtext,
          `default_community` int(11) DEFAULT NULL,
          `deleted` tinyint(4) DEFAULT NULL,
          `oldid` int(11) DEFAULT NULL,
          PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """;

    private const string GroupMemberTable = """
        CREATE TABLE `group_member` (
          `group_id` int(11) DEFAULT NULL,
          `user_id` int(11) DEFAULT NULL,
          `status` int(11) DEFAULT NULL,
          `sendmail` int(11) DEFAULT NULL,
          `entered` datetime DEFAULT NULL,
          `id` int(11) NOT NULL AUTO_INCREMENT,
          PRIMARY KEY (`id`),
          UNIQUE KEY `idx_group_member_usergroup` (`user_id`,`group_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """;

    // The legacy definitions; the user import reads their senders (I1: accounts without access or content are skipped).
    private const string ObjectsTable = """
        CREATE TABLE `objects` (
          `id` int(11) NOT NULL DEFAULT '0',
          `type_id` int(11) NOT NULL DEFAULT '0',
          `sender_id` int(11) NOT NULL DEFAULT '0',
          `group_id` int(11) DEFAULT NULL,
          `parent_id` int(11) DEFAULT NULL,
          `status` int(11) DEFAULT NULL,
          `data` longtext,
          `info` longtext,
          `entered` datetime DEFAULT NULL,
          `modified` datetime DEFAULT NULL,
          `sort_nr` int(11) DEFAULT NULL,
          `class` varchar(128) DEFAULT NULL,
          `topparent_id` int(11) DEFAULT NULL,
          PRIMARY KEY (`id`),
          KEY `idx_objects_parent_id` (`parent_id`),
          KEY `idx_objects_group_id` (`group_id`),
          KEY `idx_objects_topparent_id` (`topparent_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """;

    private const string AnnotationTable = """
        CREATE TABLE `annotation` (
          `id` int(11) NOT NULL DEFAULT '0',
          `object_id` int(11) NOT NULL DEFAULT '0',
          `sender_id` int(11) NOT NULL DEFAULT '0',
          `status` int(11) DEFAULT NULL,
          `data` longtext,
          `info` longtext,
          `entered` datetime DEFAULT NULL,
          `modified` datetime DEFAULT NULL,
          PRIMARY KEY (`id`),
          KEY `idx_comment_oid` (`object_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """;

    // Every synthetic person is a member of this legacy group unless the row says NoAccess, so it has access and is imported.
    public const int SyntheticAccessGroup = 900_000_000;

    private static int _nextId = 100_000 + Random.Shared.Next(100_000);

    private MySqlContainer _container = Create();

    public string? SkipReason { get; private set; }

    // Legacy ids are unique across the whole test run: an account kept by one test must never share its legacy id with
    // another test's row on the same iPath database.
    public static int NextId() => Interlocked.Increment(ref _nextId);

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = await TestBackend.StartWithFreshPortAsync(_container, Create, CancellationToken.None);
        }
        catch (DockerUnavailableException ex)
        {
            SkipReason = $"Docker is not reachable, tests skipped: {ex.Message}";
        }
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static MySqlContainer Create() => new MySqlBuilder(Image)
        .WithUsername("root")
        .WithPassword("legacy-test")
        .WithCommand("--character-set-server=latin1", "--collation-server=latin1_swedish_ci", "--max-connections=500")
        .Build();

    // The container is local, throwaway and holds synthetic rows only, so the connection is plain: TLS to MySQL 5.7 fails on hosts whose
    // OpenSSL 3.5 .NET negotiates differently ("SSL Authentication Error"), and what the tests check is the import, not the transport.
    private string ServerConnectionString() => new MySqlConnectionStringBuilder(_container.GetConnectionString()) { SslMode = MySqlSslMode.Disabled }.ConnectionString;

    // A fresh legacy database with the person table; returns its connection string.
    public async Task<string> CreateDatabaseAsync(CancellationToken ct, params LegacyRow[] rows)
    {
        var name = $"legacy_{Guid.NewGuid():N}";
        await using (var server = await TestBackend.RetryAsync(async () =>
        {
            var opened = new MySqlConnection(ServerConnectionString());
            try
            {
                await opened.OpenAsync(ct);
                return opened;
            }
            catch
            {
                await opened.DisposeAsync();
                throw;
            }
        }))
        {
            await new MySqlCommand($"CREATE DATABASE `{name}` CHARACTER SET latin1", server).ExecuteNonQueryAsync(ct);
        }

        // Every test has its own database and so its own pool: small pools that close idle connections quickly, so they
        // cannot pile up to the server's limit. Unpooled, the connection churn made Podman's port forwarding drop
        // connections under the full suite ("Couldn't connect to server").
        var connectionString = new MySqlConnectionStringBuilder(ServerConnectionString())
        {
            Database = name,
            MaximumPoolSize = 4,
            ConnectionIdleTimeout = 5,
        }.ConnectionString;
        await using var connection = await OpenAsync(connectionString, ct);
        await new MySqlCommand(PersonTable, connection).ExecuteNonQueryAsync(ct);
        await new MySqlCommand(GroupMemberTable, connection).ExecuteNonQueryAsync(ct);
        await new MySqlCommand(ObjectsTable, connection).ExecuteNonQueryAsync(ct);
        await new MySqlCommand(AnnotationTable, connection).ExecuteNonQueryAsync(ct);
        await InsertAsync(connectionString, ct, rows);
        return connectionString;
    }

    // As the PHP iPath wrote them: the UTF-8 bytes of every string, sent through a latin1 connection, so MySQL took each
    // byte for a latin1 character and stored that text as utf8 (double-encoded). CONVERT(bytes USING latin1) is exactly
    // that step, MySQL's own latin1 table included. A row StoredWithoutDoubleEncoding is stored as plain utf8 instead.
    public static async Task InsertAsync(string connectionString, CancellationToken ct, params LegacyRow[] rows)
    {
        await using var connection = await OpenAsync(connectionString, ct);
        foreach (var row in rows)
        {
            var value = row.StoredWithoutDoubleEncoding ? "@{0}" : "CONVERT(@{0} USING latin1)";
            var command = new MySqlCommand(
                "INSERT INTO person (id, email, username, password, confirmed, status, deleted, language, entered, modified, data, info) VALUES "
                + $"(@id, {string.Format(CultureInfo.InvariantCulture, value, "email")}, {string.Format(CultureInfo.InvariantCulture, value, "username")}, @password, NULL, @status, @deleted, 'en', "
                + $"'2010-01-01 10:00:00', '2020-01-01 10:00:00', {string.Format(CultureInfo.InvariantCulture, value, "data")}, {string.Format(CultureInfo.InvariantCulture, value, "info")})",
                connection);
            command.Parameters.AddWithValue("@id", row.Id);
            command.Parameters.AddWithValue("@password", row.StoredPassword ?? LegacyPassword.Md5Hex(row.Password));
            command.Parameters.AddWithValue("@status", row.Status);
            command.Parameters.AddWithValue("@deleted", row.Deleted);
            AddText(command, "@email", row.Email, row.StoredWithoutDoubleEncoding);
            AddText(command, "@username", row.UserName, row.StoredWithoutDoubleEncoding);
            AddText(command, "@data", Data(row), row.StoredWithoutDoubleEncoding);
            AddText(command, "@info", Info(row), row.StoredWithoutDoubleEncoding);
            await command.ExecuteNonQueryAsync(ct);
            if (!row.NoAccess)
            {
                await new MySqlCommand($"INSERT INTO group_member (group_id, user_id, status) VALUES ({SyntheticAccessGroup}, {row.Id}, 0)", connection).ExecuteNonQueryAsync(ct);
            }
        }
    }

    public static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = await OpenAsync(connectionString, ct);
        await new MySqlCommand(sql, connection).ExecuteNonQueryAsync(ct);
    }

    private static async Task<MySqlConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(connectionString) { CharacterSet = "utf8mb4" }.ConnectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    private static void AddText(MySqlCommand command, string name, string value, bool plain)
    {
        if (plain)
        {
            command.Parameters.AddWithValue(name, value);
        }
        else
        {
            command.Parameters.Add(name, MySqlDbType.Blob).Value = Encoding.UTF8.GetBytes(value);
        }
    }

    // The legacy data and info documents, written as the PHP code wrote them (flat elements, unescaped values allowed).
    private static string Data(LegacyRow row) =>
        $"<data>\n  <firstname>{Escape(row.FirstName)}</firstname>\n  <name>{Escape(row.FamilyName)}</name>\n  <institute>{Escape(row.Institute)}</institute>\n"
        + $"  <phone>{Escape(row.Phone)}</phone>\n  <street>{Escape(row.Street)}</street>\n  <zip>{Escape(row.Zip)}</zip>\n  <city>{Escape(row.City)}</city>\n"
        + $"  <country>{Escape(row.Country)}</country>\n  <specialisation>{Escape(row.Specialisation)}</specialisation>\n"
        + $"  <title>{Escape(row.Title)}</title>\n  <subspecialisation>{Escape(row.Subspecialisation)}</subspecialisation>\n"
        + $"  <qualification>{Escape(row.Qualification)}</qualification>\n  <position>{Escape(row.Position)}</position>\n</data>";

    private static string Info(LegacyRow row) =>
        $"<info>\n  <confirm_hash>{Guid.NewGuid():N}</confirm_hash>\n  <denyaccess>{row.DenyValue ?? (row.DenyAccess ? "1" : "0")}</denyaccess>\n"
        + $"  <denyreason>{Escape(row.DenyReason)}</denyreason>\n</info>";

    // Only what XML needs; every other character stays as it is, so umlauts go through the double encoding.
    private static string Escape(string? value) =>
        (value ?? string.Empty).Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
}
