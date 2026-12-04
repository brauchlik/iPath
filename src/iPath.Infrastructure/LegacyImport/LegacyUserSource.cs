using MySqlConnector;

namespace iPath.Infrastructure.LegacyImport;

// A text column of the legacy person table, as decoded in SQL, with what is needed to check that decoding: the
// column's own text, and the bytes it was stored as before MySQL took them for latin1.
public sealed record LegacyText(string? Decoded, string? Stored, byte[]? Bytes);

// One row of the legacy "person" table. Only the columns the import uses or reports on.
public sealed record LegacyPerson(
    int Id,
    LegacyText Email,
    LegacyText UserName,
    string? Password,
    int? Confirmed,
    int? Status,
    int? Deleted,
    LegacyText Data,
    LegacyText Info,
    DateTime? Entered = null);

// Reads the legacy users from the MySQL 5.7 database of the PHP iPath.
public static class LegacyUserSource
{
    // PHP wrote UTF-8 bytes through a latin1 connection, so MySQL stored every string double-encoded. Taking the
    // column back to latin1 gives the original bytes, which are UTF-8 (as iPath.NET's OldDataService decodes them).
    internal static string Decoded(string column) => $"CONVERT(CAST(CONVERT({column} USING latin1) AS BINARY) USING utf8mb4)";

    internal static string Bytes(string column) => $"CAST(CONVERT({column} USING latin1) AS BINARY)";

    private static readonly string[] TextColumns = ["email", "username", "data", "info"];

    private static readonly string Query =
        "SELECT id, password, confirmed, status, deleted, entered, "
        + string.Join(", ", TextColumns.Select(c => $"{Decoded(c)} AS {c}_decoded, {c} AS {c}_stored, {Bytes(c)} AS {c}_bytes"))
        + " FROM person ORDER BY id";

    public static async Task<List<LegacyPerson>> ReadAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = await OpenAsync(connectionString, ct);
        await using var command = new MySqlCommand(Query, connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<LegacyPerson>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new LegacyPerson(
                reader.GetInt32("id"),
                Text(reader, "email"),
                Text(reader, "username"),
                reader.IsDBNull(reader.GetOrdinal("password")) ? null : reader.GetString("password"),
                NullableInt(reader, "confirmed"),
                NullableInt(reader, "status"),
                NullableInt(reader, "deleted"),
                Text(reader, "data"),
                Text(reader, "info"),
                Entered(reader)));
        }

        return rows;
    }

    // isAdmin() of the PHP code is membership of group 1 (user.class.php: inGroup(1)).
    public const int AdminGroupId = 1;

    // I1 fix round (the maintainer): the persons with access or content: a row in group_member (any group, group 1 too), or the
    // sender of any object or annotation. The others are not imported.
    public static async Task<HashSet<int>> ReadWithAccessOrContentAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = await OpenAsync(connectionString, ct);
        await using var command = new MySqlCommand(
            "SELECT user_id FROM group_member WHERE user_id IS NOT NULL UNION SELECT sender_id FROM objects UNION SELECT sender_id FROM annotation",
            connection);
        command.CommandTimeout = 600;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var ids = new HashSet<int>();
        while (await reader.ReadAsync(ct))
        {
            ids.Add(Convert.ToInt32(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
        }

        return ids;
    }

    public static async Task<List<int>> ReadAdminGroupMembersAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = await OpenAsync(connectionString, ct);
        await using var command = new MySqlCommand("SELECT DISTINCT user_id FROM group_member WHERE group_id = @id AND user_id IS NOT NULL ORDER BY user_id", connection);
        command.Parameters.AddWithValue("@id", AdminGroupId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var ids = new List<int>();
        while (await reader.ReadAsync(ct))
        {
            ids.Add(Convert.ToInt32(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
        }

        return ids;
    }

    // utf8mb4 on the connection, whatever the configured string says: the decoded text must reach us unconverted. Zero
    // dates (0000-00-00, which the PHP code wrote) read as DateTime.MinValue instead of failing.
    internal static async Task<MySqlConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        var builder = new MySqlConnectionStringBuilder(connectionString) { CharacterSet = "utf8mb4", ConvertZeroDateTime = true };
        var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    internal static LegacyText Text(MySqlDataReader reader, string column)
    {
        var decoded = reader.GetOrdinal($"{column}_decoded");
        var stored = reader.GetOrdinal($"{column}_stored");
        var bytes = reader.GetOrdinal($"{column}_bytes");
        return new LegacyText(
            reader.IsDBNull(decoded) ? null : reader.GetString(decoded),
            reader.IsDBNull(stored) ? null : reader.GetString(stored),
            reader.IsDBNull(bytes) ? null : (byte[])reader.GetValue(bytes));
    }

    // A zero date (0000-00-00) reads as DateTime.MinValue: no date.
    private static DateTime? Entered(MySqlDataReader reader)
    {
        var ordinal = reader.GetOrdinal("entered");
        return reader.IsDBNull(ordinal) || reader.GetDateTime(ordinal) == DateTime.MinValue ? null : reader.GetDateTime(ordinal);
    }

    private static int? NullableInt(MySqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);
    }
}
