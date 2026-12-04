using System.Globalization;
using MySqlConnector;

namespace iPath.Infrastructure.LegacyImport;

public sealed partial class LegacyContentSource
{
    private readonly record struct SinceObject(int? ParentId, int GroupId, int? TopParentId, int SenderId, bool IsCase, bool Recent, bool Entered);

    // SINCE1: activity is an object entered or modified, a comment entered (either makes its group active), or a case visit.
    // An object is in the tree of every group that ReadTreeAsync would put it in (see GroupsOf). Users: senders of objects and comments entered since, whoever visited since, and every sender of an
    // object or comment in the selected groups. Dates compare in the legacy server's local time, as they are stored.
    public async Task<LegacySinceSelection> ReadSinceSelectionAsync(DateTimeOffset since, IReadOnlyCollection<int> candidateGroups, CancellationToken ct)
    {
        var local = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(since.UtcDateTime, legacyTimeZone), DateTimeKind.Unspecified);
        await using var connection = await OpenAsync(ct);

        var objects = new Dictionary<int, SinceObject>();
        await using (var command = new MySqlCommand(
            "SELECT o.id, o.class, o.parent_id, o.group_id, o.topparent_id, o.sender_id, o.status, "
            + "COALESCE(o.entered >= @since, 0) AS entered_since, COALESCE(o.modified >= @since, 0) AS modified_since FROM objects o",
            connection))
        {
            command.Parameters.AddWithValue("@since", local);
            command.CommandTimeout = 600;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var entered = Int(reader, "entered_since") != 0;
                objects[Int(reader, "id")] = new SinceObject(
                    NullableInt(reader, "parent_id"),
                    Int(reader, "group_id"),
                    NullableInt(reader, "topparent_id"),
                    Int(reader, "sender_id"),
                    Str(reader, "class") == "case" && (Int(reader, "status") & 2) == 0,
                    entered || Int(reader, "modified_since") != 0,
                    entered);
            }
        }

        // As ReadTreeAsync builds a group's tree: the objects naming the group or whose top parent names it, and everything
        // below them through parent_id. So an object is in every group of its own id, its top parent's and its ancestors'.
        var memberships = new Dictionary<int, int[]>();
        var walking = new HashSet<int>();
        int[] GroupsOf(int id)
        {
            if (memberships.TryGetValue(id, out var known))
            {
                return known;
            }

            if (!objects.TryGetValue(id, out var node) || !walking.Add(id))
            {
                return [];
            }

            var groups = new SortedSet<int>();
            if (node.GroupId > 0)
            {
                groups.Add(node.GroupId);
            }

            if (node.TopParentId is { } top && objects.TryGetValue(top, out var topNode) && topNode.GroupId > 0)
            {
                groups.Add(topNode.GroupId);
            }

            if (node.ParentId is { } parent && parent != id)
            {
                groups.UnionWith(GroupsOf(parent));
            }

            walking.Remove(id);
            return memberships[id] = [.. groups];
        }

        var active = new HashSet<int>();
        var users = new HashSet<int>();
        var authors = new Dictionary<int, HashSet<int>>();
        var cases = new Dictionary<int, int>();
        void Author(int[] groups, int sender)
        {
            foreach (var group in groups)
            {
                if (!authors.TryGetValue(group, out var set))
                {
                    authors[group] = set = [];
                }

                set.Add(sender);
            }
        }

        foreach (var (id, node) in objects)
        {
            var groups = GroupsOf(id);
            Author(groups, node.SenderId);
            if (node.Recent)
            {
                active.UnionWith(groups);
            }

            if (node.Entered)
            {
                users.Add(node.SenderId);
            }

            if (node.IsCase && node.GroupId > 0)
            {
                cases[node.GroupId] = cases.GetValueOrDefault(node.GroupId) + 1;
            }
        }

        await using (var command = new MySqlCommand(
            "SELECT a.object_id, a.sender_id, COALESCE(a.entered >= @since, 0) AS entered_since FROM annotation a",
            connection))
        {
            command.Parameters.AddWithValue("@since", local);
            command.CommandTimeout = 600;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var (groups, sender) = (GroupsOf(Int(reader, "object_id")), Int(reader, "sender_id"));
                Author(groups, sender);
                if (Int(reader, "entered_since") != 0)
                {
                    users.Add(sender);
                    active.UnionWith(groups);
                }
            }
        }

        await using (var command = new MySqlCommand("SELECT DISTINCT v.user_id FROM lastvisit v WHERE v.visitdate >= @since AND v.user_id IS NOT NULL", connection))
        {
            command.Parameters.AddWithValue("@since", local);
            command.CommandTimeout = 600;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                users.Add(Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture));
            }
        }

        var selected = candidateGroups.Where(active.Contains).ToHashSet();
        foreach (var group in selected)
        {
            users.UnionWith(authors.GetValueOrDefault(group) ?? []);
        }

        return new LegacySinceSelection(since, selected, users, cases);
    }
}
