using System.Globalization;
using iPath.Application.LegacyImport;
using MySqlConnector;

namespace iPath.Infrastructure.LegacyImport;

// Info: the group's info document (its "purpose" is the description). Blind: its non-deleted cases and how many of them
// have the legacy "hide comments" option on, counted in MySQL (the structure import reads no case).
public sealed record LegacyGroupRow(int Id, LegacyText Name, LegacyText Info, IReadOnlyList<int> CommunityIds, LegacyBlindCounts Blind);

public sealed record LegacyBlindCounts(int Flagged, int Total);

public sealed record LegacyCommunityRow(int Id, LegacyText Name, LegacyText Description);

public sealed record LegacyMemberRow(int UserId, int Status);

// The shape of one object of the tree, without its payload (a big group has hundreds of thousands of images).
public sealed record LegacyObjectRow(int Id, string Class, int? ParentId, int Status, int SortNr, int SenderId, DateTime? Entered);

public sealed record LegacyPayload(int Id, LegacyText Data);

public sealed record LegacyLastVisitRow(int UserId, int ObjectId, DateTime? VisitedOn);

public sealed record LegacyAnnotationRow(int Id, int ObjectId, int SenderId, int Status, LegacyText Data, DateTime? Entered);

// Reads the content of the old iPath (MySQL 5.7), read-only, with A4's decoding of double-encoded text: groups, their
// community links and members, the object tree of one group, payloads by id and annotations by object id.
public sealed partial class LegacyContentSource(LegacyImportSettings settings, LegacyImportOptions options, TimeZoneInfo legacyTimeZone) : ILegacyGroupDirectory
{
    // Children of a root object may have no group id (the PHP code took the group from the top parent).
    private const string GroupObjectsFilter = "(o.group_id = @group OR o.topparent_id IN (SELECT t.id FROM objects t WHERE t.group_id = @group))";

    // A case of group g that is not deleted (a null status has no bit set).
    private const string CaseOfGroup = "o.group_id = g.id AND o.class = 'case' AND (COALESCE(o.status, 0) & 2) = 0";

    // The legacy "hide comments" option as the case import reads it (PHP truthiness: present and neither empty nor "0").
    // In the real data the element holds only 0 or 1, never CDATA (counted 2026-11-02).
    private const string HideCommentsOn =
        "o.data LIKE '%<option_hidecomments>%' AND o.data NOT LIKE '%<option_hidecomments>0</option_hidecomments>%' AND o.data NOT LIKE '%<option_hidecomments></option_hidecomments>%'";

    public bool IsConfigured => settings.ConnectionString is { Length: > 0 };

    public LegacyImportOptions Options => options;

    public async Task<(IReadOnlyList<LegacyGroupInfo> Items, int TotalCount)> ListGroupsAsync(string? search, int page, int pageSize, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        var name = LegacyUserSource.Decoded("g.name");
        var filter = $"g.id <> {LegacyUserSource.AdminGroupId}" + (string.IsNullOrWhiteSpace(search) ? string.Empty : $" AND {name} LIKE @search");
        await using var count = new MySqlCommand($"SELECT COUNT(*) FROM `groups` g WHERE {filter}", connection);
        AddSearch(count, search);
        var total = Convert.ToInt32(await count.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);

        var sql = $"""
            SELECT g.id, {name} AS name,
              (SELECT COUNT(*) FROM objects o WHERE o.group_id = g.id AND o.class = 'case' AND (o.status & 2) = 0) AS cases,
              (SELECT COUNT(*) FROM group_member m WHERE m.group_id = g.id) AS members,
              (SELECT MAX(o.entered) FROM objects o WHERE o.group_id = g.id) AS last_activity
            FROM `groups` g WHERE {filter}
            ORDER BY name, g.id LIMIT @take OFFSET @skip
            """;
        await using var command = new MySqlCommand(sql, connection);
        AddSearch(command, search);
        command.Parameters.AddWithValue("@take", pageSize);
        command.Parameters.AddWithValue("@skip", (page - 1) * pageSize);
        var rows = new List<(int Id, string Name, int Cases, int Members, DateTime? Last)>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                rows.Add((reader.GetInt32("id"), Str(reader, "name") ?? string.Empty, Int(reader, "cases"), Int(reader, "members"), Date(reader, "last_activity")));
            }
        }

        var links = await CommunityLinksAsync(connection, rows.Select(r => r.Id).ToList(), ct);
        return (rows.Select(r => new LegacyGroupInfo(r.Id, r.Name, links.GetValueOrDefault(r.Id) ?? [], r.Cases, r.Members, ToUtc(r.Last))).ToList(), total);
    }

    public async Task<LegacyGroupInfo?> FindGroupAsync(int legacyGroupId, CancellationToken ct)
    {
        if (legacyGroupId == LegacyUserSource.AdminGroupId)
        {
            return null;
        }

        await using var connection = await OpenAsync(ct);
        await using var command = new MySqlCommand($"SELECT g.id, {LegacyUserSource.Decoded("g.name")} AS name FROM `groups` g WHERE g.id = @id", connection);
        command.Parameters.AddWithValue("@id", legacyGroupId);
        string? found = null;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                found = Str(reader, "name") ?? string.Empty;
            }
        }

        if (found is null)
        {
            return null;
        }

        var links = await CommunityLinksAsync(connection, [legacyGroupId], ct);
        return new LegacyGroupInfo(legacyGroupId, found, links.GetValueOrDefault(legacyGroupId) ?? [], 0, 0, null);
    }

    public async Task<LegacyGroupRow?> ReadGroupAsync(int legacyGroupId, CancellationToken ct)
    {
        if (legacyGroupId == LegacyUserSource.AdminGroupId)
        {
            return null;
        }

        await using var connection = await OpenAsync(ct);
        var sql = $"""
            SELECT g.id, {TextColumns("g.name", "name")}, {TextColumns("g.info", "info")},
              (SELECT COUNT(*) FROM objects o WHERE {CaseOfGroup}) AS cases,
              (SELECT COUNT(*) FROM objects o WHERE {CaseOfGroup} AND {HideCommentsOn}) AS flagged
            FROM `groups` g WHERE g.id = @id
            """;
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@id", legacyGroupId);
        command.CommandTimeout = 600;
        (LegacyText Name, LegacyText Info, LegacyBlindCounts Blind)? found = null;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                found = (LegacyUserSource.Text(reader, "name"), LegacyUserSource.Text(reader, "info"), new LegacyBlindCounts(Int(reader, "flagged"), Int(reader, "cases")));
            }
        }

        if (found is not { } group)
        {
            return null;
        }

        var links = await CommunityLinksAsync(connection, [legacyGroupId], ct);
        return new LegacyGroupRow(legacyGroupId, group.Name, group.Info, links.GetValueOrDefault(legacyGroupId)?.Select(l => l.LegacyId).ToList() ?? [], group.Blind);
    }

    // I1, the structure import's default selection: every group (but the admin group 1) with at least one case that is
    // not deleted, by ascending id.
    public async Task<List<int>> ReadGroupsWithCasesAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = new MySqlCommand(
            $"SELECT g.id FROM `groups` g WHERE g.id <> {LegacyUserSource.AdminGroupId} AND EXISTS (SELECT 1 FROM objects o WHERE {CaseOfGroup}) ORDER BY g.id",
            connection);
        command.CommandTimeout = 600;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var ids = new List<int>();
        while (await reader.ReadAsync(ct))
        {
            ids.Add(Int(reader, "id"));
        }

        return ids;
    }

    public async Task<List<LegacyCommunityRow>> ReadCommunitiesAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var rows = new List<LegacyCommunityRow>();
        if (ids.Count == 0)
        {
            return rows;
        }

        await using var connection = await OpenAsync(ct);
        await using var command = new MySqlCommand(
            $"SELECT c.id, {TextColumns("c.name", "name")}, {TextColumns("c.description", "description")} FROM community c WHERE c.id IN ({string.Join(',', ids)})",
            connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new LegacyCommunityRow(Int(reader, "id"), LegacyUserSource.Text(reader, "name"), LegacyUserSource.Text(reader, "description")));
        }

        return rows;
    }

    public async Task<List<LegacyMemberRow>> ReadMembersAsync(int legacyGroupId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = new MySqlCommand(
            "SELECT user_id, status FROM group_member WHERE group_id = @id AND user_id IS NOT NULL ORDER BY user_id",
            connection);
        command.Parameters.AddWithValue("@id", legacyGroupId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<LegacyMemberRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new LegacyMemberRow(Int(reader, "user_id"), Int(reader, "status")));
        }

        return rows;
    }

    // In the real database almost no child names its group or top parent (group id 0 or negative, top parent null): the
    // tree is the group's objects plus everything below them through parent_id, read level by level (MySQL 5.7 has no
    // recursive CTE).
    public async Task<List<LegacyObjectRow>> ReadTreeAsync(int legacyGroupId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        const string Columns = "SELECT o.id, o.class, o.parent_id, o.status, o.sort_nr, o.sender_id, o.entered FROM objects o";
        var rows = new Dictionary<int, LegacyObjectRow>();
        var level = await ReadObjectsAsync(connection, $"{Columns} WHERE {GroupObjectsFilter}", legacyGroupId, rows, ct);
        while (level.Count > 0)
        {
            var next = new List<int>();
            foreach (var parents in level.Chunk(1000))
            {
                next.AddRange(await ReadObjectsAsync(connection, $"{Columns} WHERE o.parent_id IN ({string.Join(',', parents)})", legacyGroupId, rows, ct));
            }

            level = next;
        }

        return rows.Values.OrderBy(r => r.Id).ToList();
    }

    // Adds the rows not seen yet and returns their ids (a cycle in parent_id ends here).
    private static async Task<List<int>> ReadObjectsAsync(MySqlConnection connection, string sql, int legacyGroupId, Dictionary<int, LegacyObjectRow> rows, CancellationToken ct)
    {
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@group", legacyGroupId);
        command.CommandTimeout = 600;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var added = new List<int>();
        while (await reader.ReadAsync(ct))
        {
            var row = new LegacyObjectRow(
                Int(reader, "id"),
                Str(reader, "class") ?? string.Empty,
                NullableInt(reader, "parent_id"),
                Int(reader, "status"),
                Int(reader, "sort_nr"),
                Int(reader, "sender_id"),
                Date(reader, "entered"));
            if (rows.TryAdd(row.Id, row))
            {
                added.Add(row.Id);
            }
        }

        return added;
    }

    public async Task<Dictionary<int, LegacyPayload>> ReadPayloadsAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var payloads = new Dictionary<int, LegacyPayload>();
        if (ids.Count == 0)
        {
            return payloads;
        }

        await using var connection = await OpenAsync(ct);
        await using var command = new MySqlCommand(
            $"SELECT o.id, {TextColumns("o.data", "data")} FROM objects o WHERE o.id IN ({string.Join(',', ids)})",
            connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = Int(reader, "id");
            payloads[id] = new LegacyPayload(id, LegacyUserSource.Text(reader, "data"));
        }

        return payloads;
    }

    public async Task<List<LegacyAnnotationRow>> ReadAnnotationsAsync(IReadOnlyCollection<int> objectIds, CancellationToken ct)
    {
        var rows = new List<LegacyAnnotationRow>();
        if (objectIds.Count == 0)
        {
            return rows;
        }

        await using var connection = await OpenAsync(ct);
        await using var command = new MySqlCommand(
            $"SELECT a.id, a.object_id, a.sender_id, a.status, {TextColumns("a.data", "data")}, a.entered FROM annotation a WHERE a.object_id IN ({string.Join(',', objectIds)}) ORDER BY a.id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var entered = Date(reader, "entered");
            rows.Add(new LegacyAnnotationRow(
                Int(reader, "id"),
                Int(reader, "object_id"),
                Int(reader, "sender_id"),
                LegacyContentMapping.AnnotationStatusOf(Int(reader, "status"), entered),
                LegacyUserSource.Text(reader, "data"),
                entered));
        }

        return rows;
    }

    // IMP1 --estimate: the annotation rows on these objects, counted in MySQL without reading a text.
    public async Task<int> CountAnnotationsAsync(IReadOnlyCollection<int> objectIds, CancellationToken ct)
    {
        var total = 0;
        if (objectIds.Count == 0)
        {
            return total;
        }

        await using var connection = await OpenAsync(ct);
        foreach (var ids in objectIds.Chunk(1000))
        {
            await using var command = new MySqlCommand($"SELECT COUNT(*) FROM annotation a WHERE a.object_id IN ({string.Join(',', ids)})", connection);
            command.CommandTimeout = 600;
            total += Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
        }

        return total;
    }

    // PROG2: the cases that are not deleted per group, for the progress percentage; counts only. Top-level cases only, as the
    // import takes them (LegacyTree: a case below another case is a nested case, not imported as a case).
    public async Task<Dictionary<int, int>> ReadCaseCountsAsync(IReadOnlyCollection<int> groupIds, CancellationToken ct)
    {
        var counts = new Dictionary<int, int>();
        if (groupIds.Count == 0)
        {
            return counts;
        }

        await using var connection = await OpenAsync(ct);
        foreach (var ids in groupIds.Chunk(1000))
        {
            await using var command = new MySqlCommand(
                $"SELECT g.id, COUNT(*) AS cases FROM `groups` g JOIN objects o ON {CaseOfGroup} AND (o.parent_id IS NULL OR o.parent_id <= 0 OR o.parent_id = o.id) WHERE g.id IN ({string.Join(',', ids)}) GROUP BY g.id",
                connection);
            command.CommandTimeout = 600;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                counts[Int(reader, "id")] = Int(reader, "cases");
            }
        }

        return counts;
    }

    // The last visits of these objects, cases and their documents (legacy table lastvisit, unique per user and object).
    public async Task<List<LegacyLastVisitRow>> ReadLastVisitsAsync(IReadOnlyCollection<int> objectIds, CancellationToken ct)
    {
        var rows = new List<LegacyLastVisitRow>();
        if (objectIds.Count == 0)
        {
            return rows;
        }

        await using var connection = await OpenAsync(ct);
        foreach (var ids in objectIds.Chunk(1000))
        {
            await using var command = new MySqlCommand(
                $"SELECT v.user_id, v.object_id, v.visitdate FROM lastvisit v WHERE v.object_id IN ({string.Join(',', ids)}) AND v.user_id IS NOT NULL ORDER BY v.object_id, v.user_id",
                connection);
            command.CommandTimeout = 600;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new LegacyLastVisitRow(Int(reader, "user_id"), Int(reader, "object_id"), Date(reader, "visitdate")));
            }
        }

        return rows;
    }

    // Legacy DATETIME columns hold the server's local time.
    public DateTimeOffset? ToUtc(DateTime? local)
    {
        if (local is not { } value)
        {
            return null;
        }

        var unspecified = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, legacyTimeZone.GetUtcOffset(unspecified)).ToUniversalTime();
    }

    private static string TextColumns(string column, string alias) =>
        $"{LegacyUserSource.Decoded(column)} AS {alias}_decoded, {column} AS {alias}_stored, {LegacyUserSource.Bytes(column)} AS {alias}_bytes";

    private async Task<MySqlConnection> OpenAsync(CancellationToken ct) =>
        await LegacyUserSource.OpenAsync(
            settings.ConnectionString ?? throw new InvalidOperationException("The legacy database is not configured."),
            ct);

    // The one query for a group's community links, for the start check and the job alike: a link to a community that
    // no longer exists is ignored.
    private static async Task<Dictionary<int, List<LegacyCommunityRef>>> CommunityLinksAsync(MySqlConnection connection, List<int> groupIds, CancellationToken ct)
    {
        var links = new Dictionary<int, List<LegacyCommunityRef>>();
        if (groupIds.Count == 0)
        {
            return links;
        }

        await using var command = new MySqlCommand(
            $"SELECT DISTINCT l.group_id, c.id, {LegacyUserSource.Decoded("c.name")} AS name FROM community_group l JOIN community c ON c.id = l.community_id "
            + $"WHERE l.group_id IN ({string.Join(',', groupIds)}) ORDER BY l.group_id, c.id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var groupId = Int(reader, "group_id");
            if (!links.TryGetValue(groupId, out var list))
            {
                links[groupId] = list = [];
            }

            list.Add(new LegacyCommunityRef(Int(reader, "id"), Str(reader, "name") ?? string.Empty));
        }

        return links;
    }

    private static void AddSearch(MySqlCommand command, string? search)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            var escaped = search.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            command.Parameters.AddWithValue("@search", $"%{escaped}%");
        }
    }

    private static int Int(MySqlDataReader reader, string column) => NullableInt(reader, column) ?? 0;

    private static int? NullableInt(MySqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static string? Str(MySqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static DateTime? Date(MySqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) || reader.GetDateTime(ordinal) == DateTime.MinValue ? null : reader.GetDateTime(ordinal);
    }
}
