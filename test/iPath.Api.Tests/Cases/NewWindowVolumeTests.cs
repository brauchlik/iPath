using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace iPath.Api.Tests.Cases;

// NEW1 volume check, NOT part of the normal run (Explicit): a synthetic Postgres database of the size of a large import
// (about 100,000 cases in 40 groups, one of about 30,000 and one small of about 2,000, about 260k comments, a share of blind cases, the reader
// visited 60 % of the cases), no real data. It times "my groups", the small and the big group's first page and the sidebar
// counts over HTTP, before and after VACUUM (ANALYZE) (the app itself runs with jit off), and writes the SQL, the time and EXPLAIN (ANALYZE, BUFFERS) of every
// command of a request to a file. Run: dotnet test --project test/iPath.Api.Tests --filter-class "*NewWindowVolumeTests" --explicit on
// (the label of the run goes into the file name: set NEWWINDOW_LABEL; NEWWINDOW_VISITS=empty seeds no visits except one). Autovacuum is switched off on the big tables so that
// "no statistics yet" is what is measured first.
public sealed class NewWindowVolumeTests
{
    private const int SmallGroupCases = 2_070;
    private const int BigGroupCases = 28_577;
    private const int TotalCases = 98_563;
    private const int Groups = 40;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Explicit = true, Timeout = 3_600_000)]
    public async Task Volume_MyGroupsAndGroupLists_TimingsAndPlans()
    {
        var capture = new Capture();
        await using var _factory = new PostgresApiFactory { ExtraServices = services => services.AddSingleton<IInterceptor>(capture) };
        await _factory.InitializeAsync();
        _factory.SkipIfUnavailable();
        _ = _factory.Services;
        var community = await _factory.CreateCommunityAsync(Ct, "Volume");
        var (reader, readerAccount) = await _factory.SignedInClientAsync("volreader", Ct);
        var (_, sender) = await _factory.SignedInClientAsync("volsender", Ct);
        var (_, sender2) = await _factory.SignedInClientAsync("volsender2", Ct);
        var groups = new List<(Guid Id, int Cases)>();
        var rest = (TotalCases - BigGroupCases - SmallGroupCases) / (Groups - 2);
        for (var i = 0; i < Groups; i++)
        {
            var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
            await _factory.AddGroupMemberAsync(group.Id, readerAccount.Id, Ct);
            groups.Add((group.Id, i == 0 ? BigGroupCases : i == 1 ? SmallGroupCases : rest));
        }

        var sampleGroup = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var sampleCase = await _factory.CreateCaseAsync(sampleGroup.Id, sender.Id, CaseState.Published, Ct);
        var sampleComment = await _factory.AddCommentAsync(sampleCase.Id, sender.Id, "Sample", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddGroupMemberAsync(sampleGroup.Id, readerAccount.Id, Ct);
        (await reader.PostAsync($"/api/cases/{sampleCase.Id}/visit", null, Ct)).EnsureSuccessStatusCode();

        var connectionString = await _factory.WithDbContextAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        foreach (var table in new[] { "cases", "comments", "case_visits" })
        {
            await ExecAsync(connection, $"ALTER TABLE {table} SET (autovacuum_enabled = false)");
        }

        var now = _factory.Time.GetUtcNow();
        var seed = Stopwatch.StartNew();
        await SeedAsync(connection, groups, sampleCase.Id, sampleComment.Id, readerAccount.Id, sender.Id, sender2.Id, now);
        var summary = new StringBuilder();
        summary.AppendLine(CultureInfo.InvariantCulture, $"Seed: {seed.Elapsed.TotalSeconds:F0} s. cases={await ScalarAsync(connection, "select count(*) from cases")}, comments={await ScalarAsync(connection, "select count(*) from comments")}, visits={await ScalarAsync(connection, "select count(*) from case_visits")} (reader: {await ScalarAsync(connection, $"select count(*) from case_visits where user_id = '{readerAccount.Id}'")}), blind={await ScalarAsync(connection, "select count(*) from cases where comments_hidden_until_own_comment")}, in the 30 day window={await ScalarAsync(connection, $"select count(*) from cases where entered_on >= '{now.AddDays(-30):O}'")}");

        var probe = reader;
        var urls = new (string Name, string Url)[]
        {
            ("my groups", "/api/groups"),
            ("small group page 1", $"/api/groups/{groups[1].Id}/cases?pageSize=25"),
            ("big group page 1", $"/api/groups/{groups[0].Id}/cases?pageSize=25"),
            ("sidebar counts", "/api/cases/counts"),
        };
        foreach (var phase in new[] { "no statistics (autovacuum off, fresh load)", "after VACUUM (ANALYZE)" })
        {
            if (phase == "after VACUUM (ANALYZE)")
            {
                foreach (var table in new[] { "cases", "comments", "case_visits", "groups", "group_members" })
                {
                    await ExecAsync(connection, $"VACUUM (ANALYZE) {table}");
                }
            }

            summary.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"== {phase}");
            foreach (var (name, url) in urls)
            {
                for (var run = 1; run <= 2; run++)
                {
                    capture.Commands.Clear();
                    var watch = Stopwatch.StartNew();
                    var response = await probe.GetAsync(url, Ct);
                    var elapsed = watch.Elapsed;
                    summary.AppendLine(CultureInfo.InvariantCulture, $"{name}, run {run}: HTTP {(int)response.StatusCode} in {elapsed.TotalMilliseconds:F0} ms; SQL commands: {string.Join(", ", capture.Commands.Select(c => $"{c.Elapsed.TotalMilliseconds:F0} ms"))}");
                    if (run == 2)
                    {
                        foreach (var command in capture.Commands.OrderByDescending(c => c.Elapsed).Take(3).Where(c => c.Elapsed > TimeSpan.FromMilliseconds(50)))
                        {
                            summary.AppendLine(CultureInfo.InvariantCulture, $"-- {name}: command of {command.Elapsed.TotalMilliseconds:F0} ms").AppendLine(command.Sql);
                            summary.AppendLine(await ExplainAsync(connectionString, command));
                        }
                    }
                }
            }
        }

        var label = Environment.GetEnvironmentVariable("NEWWINDOW_LABEL") ?? "run";
        var file = Path.Combine(Path.GetTempPath(), $"newwindow-volume-{label}.txt");
        await File.WriteAllTextAsync(file, summary.ToString(), Ct);
        Console.WriteLine(summary.ToString());
        Console.WriteLine($"Written to {file}");
    }

    private static async Task SeedAsync(NpgsqlConnection c, List<(Guid Id, int Cases)> groups, Guid sampleCase, Guid sampleComment, Guid reader, Guid sender, Guid sender2, DateTimeOffset now)
    {
        await ExecAsync(c, "create temp table seed_groups(gid uuid, n int)");
        foreach (var (id, count) in groups)
        {
            await ExecAsync(c, "insert into seed_groups values (@g, @n)", ("g", id), ("n", count));
        }

        // Entered: 3 % inside the last 30 days, the rest spread over ten years. 15 % of the cases are blind. Published = entered.
        await CopyAsync(c, "cases", sampleCase, $"""
            (select g.gid as group_id, i, (@now::timestamptz - (case when random() < 0.03 then random() * 30 else 30 + random() * 3600 end) * interval '1 day') as entered,
                    random() < 0.15 as blind, case when random() < 0.5 then @s1 else @s2 end as owner
             from seed_groups g, lateral generate_series(1, g.n) i) d
            """,
            new Dictionary<string, string>
            {
                ["id"] = "gen_random_uuid()",
                ["group_id"] = "d.group_id",
                ["owner_id"] = "d.owner",
                ["entered_on"] = "d.entered",
                ["published_on"] = "d.entered",
                ["legacy_id"] = "null",
                ["comments_hidden_until_own_comment"] = "d.blind",
                ["title"] = "'Case ' || d.i",
            },
            ("now", now), ("s1", sender), ("s2", sender2));

        var seeded = "c.group_id in (select gid from seed_groups)";
        await CopyAsync(c, "comments", sampleComment, $"""
            (select c.id as case_id, least(c.entered_on + random() * interval '30 days', @now::timestamptz) as posted,
                    case when random() < 0.05 then @r when random() < 0.5 then @s1 else @s2 end as author
             from cases c, generate_series(1, 5) k where {seeded} and random() < 0.53) d
            """,
            new Dictionary<string, string>
            {
                ["id"] = "gen_random_uuid()",
                ["case_id"] = "d.case_id",
                ["author_id"] = "d.author",
                ["posted_on"] = "d.posted",
                ["editable_until"] = "d.posted",
                ["legacy_id"] = "null",
            },
            ("now", now), ("r", reader), ("s1", sender), ("s2", sender2));

        var visitSample = (Guid)(await ScalarAsync(c, "select id from case_visits limit 1"))!;
        var shares = Environment.GetEnvironmentVariable("NEWWINDOW_VISITS") == "empty" ? [] : new[] { (reader, 0.6), (sender, 0.3) };
        foreach (var (user, share) in shares)
        {
            await CopyAsync(c, "case_visits", visitSample, $"""
                (select c.id as case_id, least(c.published_on + interval '1 day', @now::timestamptz) as visited
                 from cases c where {seeded} and random() < {share.ToString(CultureInfo.InvariantCulture)}) d
                """,
                new Dictionary<string, string>
                {
                    ["id"] = "gen_random_uuid()",
                    ["user_id"] = "@u",
                    ["case_id"] = "d.case_id",
                    ["last_visited_on"] = "d.visited",
                },
                ("now", now), ("u", user));
        }
    }

    private static async Task CopyAsync(NpgsqlConnection c, string table, Guid sampleId, string driver, Dictionary<string, string> overrides, params (string Name, object Value)[] parameters)
    {
        var columns = new List<string>();
        await using (var cmd = new NpgsqlCommand("select column_name from information_schema.columns where table_name = @t and table_schema = current_schema() order by ordinal_position", c))
        {
            cmd.Parameters.AddWithValue("t", table);
            await using var reader = await cmd.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                columns.Add(reader.GetString(0));
            }
        }

        var list = string.Join(", ", columns.Select(col => overrides.TryGetValue(col, out var expression) ? expression : $"s.\"{col}\""));
        var sql = $"insert into {table} ({string.Join(", ", columns.Select(col => $"\"{col}\""))}) select {list} from (select * from {table} where id = @sample) s cross join {driver}";
        await ExecAsync(c, sql, parameters.Append(("sample", sampleId)).ToArray());
    }

    private static async Task ExecAsync(NpgsqlConnection c, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, c) { CommandTimeout = 1800 };
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        return await cmd.ExecuteScalarAsync(Ct);
    }

    private static async Task<string> ExplainAsync(string connectionString, Capture.Recorded command)
    {
        await using var c = new NpgsqlConnection(connectionString);
        await c.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS) " + command.Sql, c) { CommandTimeout = 600 };
        foreach (var p in command.Parameters)
        {
            cmd.Parameters.Add(p.Clone());
        }

        var text = new StringBuilder();
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            text.AppendLine(reader.GetString(0));
        }

        return text.ToString();
    }

    private sealed class Capture : DbCommandInterceptor
    {
        public sealed record Recorded(string Sql, NpgsqlParameter[] Parameters, TimeSpan Elapsed);

        public ConcurrentBag<Recorded> Commands { get; } = [];

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Record(command, eventData);
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
        {
            Record(command, eventData);
            return base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
        }

        private void Record(DbCommand command, CommandExecutedEventData eventData)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Commands.Add(new Recorded(command.CommandText, command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToArray(), eventData.Duration));
            }
        }
    }
}
