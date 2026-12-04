using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace iPath.Api.Tests.Cases;

// ROW1 stage 1 query check, NOT part of the normal run (Explicit): what the new list columns, sorts, flags and counts of mockup 24 cost on a
// large group, on Postgres 17 (VACUUM ANALYZE, jit off as the app runs) and on Sqlite. Synthetic data only. The queries are the
// handler's own (ListGroupCases) rebuilt here with the new members, so the SQL is what EF generates for them. Run:
// dotnet test --project test/iPath.Api.Tests --filter-class "*RowQueryVolumeTests" --explicit only
// Results: <temp>/rowquery-<provider>.txt, plans: <temp>/rowquery-<provider>-plans.txt. ROWQUERY_QUICK=1 shrinks the run (seed and loops) for a smoke check.
public sealed class RowQueryVolumeTests
{
    private const int BigImported = 28_577;
    private const int BigMixed = 20_000;
    private const int Small = 2_070;
    private static readonly string[] Sorts = ["newest", "oldest", "activity", "title", "sender", "type", "accession", "site"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool Quick => Environment.GetEnvironmentVariable("ROWQUERY_QUICK") == "1";

    // ROWQUERY_SIZE=big restores the stage-1 content (3 to 8 KB of poorly compressible text in every case, about 5.7 KB stored); the default is the
    // distribution measured on a large local import (over 100,000 cases): stored jsonb median 380 B, p90 769 B, about 0.4 % over 2 KB, max about 7 KB.
    private static bool BigContent => Environment.GetEnvironmentVariable("ROWQUERY_SIZE") == "big";

    private const string RealisticLength = """
        (case when q.r5 < 0.5 then 60 + q.r5 * 390
              when q.r5 < 0.9 then 255 + (q.r5 - 0.5) / 0.4 * 390
              when q.r5 < 0.996 then 645 + (q.r5 - 0.9) / 0.096 * 855
              else 2000 + (q.r5 - 0.996) / 0.004 * 4800 end)::int
        """;

    [Fact(Explicit = true, Timeout = 7_200_000)]
    public async Task Postgres_SortsFlagsAndCounts_TimingsAndPlans()
    {
        var capture = new Capture();
        await using var factory = new PostgresApiFactory { ExtraServices = services => services.AddSingleton<IInterceptor>(capture) };
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();
        _ = factory.Services;
        var scene = await SceneAsync(factory);
        var connectionString = await factory.WithDbContextAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        foreach (var table in new[] { "cases", "comments", "case_visits", "case_documents", "case_images" })
        {
            await ExecAsync(connection, $"ALTER TABLE {table} SET (autovacuum_enabled = false)");
        }

        var now = factory.Time.GetUtcNow();
        var seed = Stopwatch.StartNew();
        var groups = scene.Groups.Select((g, i) => (g, i == 0 ? BigImported : i == 1 ? Small : i == 2 ? BigMixed : (98_563 - BigImported - Small - BigMixed) / (scene.Groups.Count - 3), i == 0)).ToList();
        if (Quick)
        {
            groups = groups.Select(x => (x.g, x.Item2 / 20, x.Item3)).ToList();
        }

        await SeedPostgresAsync(connection, groups, scene, now);
        foreach (var table in new[] { "cases", "comments", "case_visits", "case_documents", "case_images", "users", "user_profiles", "groups", "group_members" })
        {
            await ExecAsync(connection, $"VACUUM (ANALYZE) {table}");
        }

        var summary = new StringBuilder();
        summary.AppendLine(CultureInfo.InvariantCulture, $"Seed and VACUUM ANALYZE: {seed.Elapsed.TotalSeconds:F0} s. Postgres {await ScalarAsync(connection, "show server_version")}, jit in the app session: {await factory.WithDbContextAsync(async db => (await db.Database.SqlQueryRaw<string>("select current_setting('jit') as \"Value\"").ToListAsync(Ct))[0])}");
        summary.AppendLine(await DescribeAsync(connection));
        var plans = new StringBuilder();
        var bench = new Bench(factory, capture, connectionString, scene.Actor, now, summary, plans);
        await RunAllAsync(bench, scene, groups.Select(x => (x.g, x.Item2)).ToList(), postgres: true);

        await Save("postgres", summary, plans);
    }

    [Fact(Explicit = true, Timeout = 7_200_000)]
    public async Task Sqlite_SortsFlagsAndCounts_Timings()
    {
        var capture = new Capture();
        await using var factory = new SqliteApiFactory { ExtraServices = services => services.AddSingleton<IInterceptor>(capture) };
        await factory.InitializeAsync();
        _ = factory.Services;
        var scene = await SceneAsync(factory, groupCount: 10);
        var path = await factory.WithDbContextAsync(db => Task.FromResult(new SqliteConnectionStringBuilder(db.Database.GetConnectionString()!).DataSource));
        var now = factory.Time.GetUtcNow();
        var seed = Stopwatch.StartNew();
        var groups = scene.Groups.Select((g, i) => (g, i == 0 ? BigImported : i == 1 ? Small : i == 2 ? BigMixed : 1_800, i == 0)).ToList();
        if (Quick)
        {
            groups = groups.Select(x => (x.g, x.Item2 / 20, x.Item3)).ToList();
        }

        await using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            await connection.OpenAsync(Ct);
            await SeedSqliteAsync(connection, groups, scene, now);
            await ExecAsync(connection, "ANALYZE");
        }

        var summary = new StringBuilder();
        summary.AppendLine(CultureInfo.InvariantCulture, $"Seed and ANALYZE: {seed.Elapsed.TotalSeconds:F0} s. Sqlite file {new FileInfo(path).Length / 1_048_576} MB");
        var bench = new Bench(factory, capture, null, scene.Actor, now, summary, new StringBuilder());
        await RunAllAsync(bench, scene, groups.Select(x => (x.g, x.Item2)).ToList(), postgres: false);
        await Save("sqlite", summary, new StringBuilder());
    }

    private static async Task Save(string label, StringBuilder summary, StringBuilder plans)
    {
        var folder = Path.GetTempPath();
        await File.WriteAllTextAsync(Path.Combine(folder, $"rowquery-{label}.txt"), summary.ToString(), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, $"rowquery-{label}-plans.txt"), plans.ToString(), Ct);
        Console.WriteLine(summary.ToString());
        Console.WriteLine($"Written to {folder}rowquery-{label}.txt");
    }

    private sealed record Scene(Actor Actor, Guid ReaderId, Guid SampleCase, Guid SampleComment, Guid SampleDocument, Guid Sender, Guid Sender2, Guid SampleGroup, List<Guid> Groups, HttpClient Reader);

    private static async Task<Scene> SceneAsync(ApiFactory factory, int groupCount = 40)
    {
        var community = await factory.CreateCommunityAsync(Ct, "Volume");
        var (reader, readerAccount) = await factory.SignedInClientAsync("volreader", Ct);
        var (_, sender) = await factory.SignedInClientAsync("volsender", Ct);
        var (_, sender2) = await factory.SignedInClientAsync("volsender2", Ct);
        var groups = new List<Guid>();
        for (var i = 0; i < groupCount; i++)
        {
            var group = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
            await factory.AddGroupMemberAsync(group.Id, readerAccount.Id, Ct);
            groups.Add(group.Id);
        }

        var sampleGroup = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var sampleCase = await factory.CreateCaseAsync(sampleGroup.Id, sender.Id, CaseState.Published, Ct);
        var sampleComment = await factory.AddCommentAsync(sampleCase.Id, sender.Id, "Sample", factory.Time.GetUtcNow(), Ct);
        var sampleImage = await factory.AddImageAsync(sampleCase.Id, 1, "a.jpg", "image/jpeg", null, Ct);
        await factory.AddGroupMemberAsync(sampleGroup.Id, readerAccount.Id, Ct);
        (await reader.PostAsync($"/api/cases/{sampleCase.Id}/visit", null, Ct)).EnsureSuccessStatusCode();
        return new Scene(new Actor(readerAccount.Id, false, false, null), readerAccount.Id, sampleCase.Id, sampleComment.Id, sampleImage.Id, sender.Id, sender2.Id, sampleGroup.Id, groups, reader);
    }

    private static async Task RunAllAsync(Bench bench, Scene scene, List<(Guid Id, int Cases)> groups, bool postgres)
    {
        var scenarios = new (string Name, Guid Id, int Cases)[]
        {
            ("small mixed group", groups[1].Id, groups[1].Cases),
            ("big imported group (no values)", groups[0].Id, groups[0].Cases),
            ("big mixed group", groups[2].Id, groups[2].Cases),
        };
        var big = scenarios[2];
        var s = bench.Summary;

        var baseline = Environment.GetEnvironmentVariable("ROWQUERY_BASE") != "0";
        if (baseline)
        {
            await RunBaselineAsync(bench, scene, scenarios, postgres);
        }

        s.AppendLine().AppendLine("## F. The page in two steps (narrow sort query, then the 25 rows by id plus both count queries); u and t as before");
        foreach (var sc in scenarios)
        {
            await bench.TwoStepSetAsync(sc.Name, sc.Id, sc.Cases, Sorts, sargable: false, explain: postgres && sc.Id == scenarios[2].Id);
        }

        if (postgres)
        {
            s.AppendLine().AppendLine("## E. With throw-away indexes on the synthetic database (what an index would give; none exist in the product)");
            await RunIndexExperimentAsync(bench, scenarios);
        }
        else
        {
            s.AppendLine().AppendLine("## E. One expression index on Sqlite (accession), throw-away");
            await bench.SqliteIndexAsync(scenarios);
        }
    }

    private static async Task RunBaselineAsync(Bench bench, Scene scene, (string Name, Guid Id, int Cases)[] scenarios, bool postgres)
    {
        var big = scenarios[2];
        var s = bench.Summary;
        s.AppendLine().AppendLine("## A. Existing sorts over HTTP (page 1, 25 rows, second request)");
        foreach (var sc in scenarios)
        {
            foreach (var sort in new[] { "newest", "oldest", "activity", "title", "sender", "type", "accession", "bodysite", "accession-desc" })
            {
                await bench.HttpAsync(scene.Reader, $"{sc.Name}, sort={sort}", $"/api/groups/{sc.Id}/cases?pageSize=25&sort={sort}");
            }
        }

        s.AppendLine().AppendLine("## B. Page query with every sort, rebuilt with the new members (u = unread count, t = total count, p = page query; ms)");
        foreach (var sc in scenarios)
        {
            foreach (var sort in Sorts)
            {
                var explain = postgres && (sc.Id == scenarios[1].Id || sc.Id == scenarios[0].Id);
                await bench.PageAsync($"{sc.Name}, {sort}, page 1", sc.Id, sort, new Filter(null, false), null, 0, explain);
                var cursor = await bench.CursorAtAsync(sc.Id, sort, sc.Cases * 6 / 10);
                await bench.PageAsync($"{sc.Name}, {sort}, keyset after position {sc.Cases * 6 / 10}", sc.Id, sort, new Filter(null, false), cursor, 0, explain: postgres && sc.Id == scenarios[1].Id);
            }
        }

        s.AppendLine().AppendLine("## C. Flags over the whole filtered scope: 3 x Any (a), one GroupBy with 3 counts (b), total and flags in one (c)");
        foreach (var sc in new[] { scenarios[1], scenarios[0], scenarios[2] })
        {
            foreach (var (name, filter) in new (string, Filter)[] { ("no filter", new Filter(null, false)), ("search 'case 1' (common)", new Filter("case 1", false)), ("search 'case 2770' (rare)", new Filter("case 2770", false)), ("unread", new Filter(null, true)) })
            {
                var explain = postgres && sc.Id != scenarios[1].Id && (name is "no filter" or "search 'case 1' (common)");
                await bench.FlagsAsync($"{sc.Name}, {name}", sc.Id, filter, explain);
            }
        }

        s.AppendLine().AppendLine("## D. imageCount and commentCount for the 25 rows of page 1 (big mixed group)");
        await bench.CountsAsync(big.Id);
    }

    private static async Task RunIndexExperimentAsync(Bench bench, (string Name, Guid Id, int Cases)[] scenarios)
    {
        var s = bench.Summary;
        var steps = new (string Name, string[] Ddl)[]
        {
            ("sort index (group_id, coalesce(key,''), id) on type, accession, site", new[]
            {
                "CREATE INDEX x_type ON cases (group_id, (COALESCE(content ->> 'CaseType', '')), id)",
                "CREATE INDEX x_acc ON cases (group_id, (COALESCE(content ->> 'AccessionNo', '')), id)",
                "CREATE INDEX x_site ON cases (group_id, (COALESCE(content ->> 'BodySiteCode', '')), id)",
            }),
            ("title index (group_id, upper(title), id), for comparison with the existing title sort", new[] { "CREATE INDEX x_title ON cases (group_id, (UPPER(title)), id)" }),
            ("partial indexes for the flags (group_id) where key is not null", new[]
            {
                "CREATE INDEX x_fa ON cases (group_id) WHERE content ->> 'AccessionNo' IS NOT NULL",
                "CREATE INDEX x_fs ON cases (group_id) WHERE content ->> 'BodySiteCode' IS NOT NULL",
                "CREATE INDEX x_ft ON cases (group_id) WHERE content ->> 'CaseType' IS NOT NULL",
            }),
        };
        await using var connection = new NpgsqlConnection(bench.ConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var (name, ddl) in steps)
        {
            var watch = Stopwatch.StartNew();
            foreach (var statement in ddl)
            {
                await ExecAsync(connection, statement);
            }

            await ExecAsync(connection, "VACUUM (ANALYZE) cases");
            s.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"### {name} (built in {watch.Elapsed.TotalSeconds:F1} s; cases heap {await ScalarAsync(connection, "select pg_size_pretty(pg_relation_size('cases'))")}, indexes {await ScalarAsync(connection, "select string_agg(indexrelname || ' ' || pg_size_pretty(pg_relation_size(indexrelid)), ', ') from pg_stat_user_indexes where relname = 'cases' and indexrelname like 'x\\_%'")})");
            foreach (var sc in scenarios)
            {
                if (name.StartsWith("sort", StringComparison.Ordinal))
                {
                    var sorts = new[] { "type", "accession", "site" };
                    s.AppendLine("(one-step page query, as in B)");
                    foreach (var sort in sorts)
                    {
                        await bench.PageAsync($"{sc.Name}, {sort}, page 1", sc.Id, sort, new Filter(null, false), null, 0, explain: false);
                    }

                    s.AppendLine("(two steps, or-form keyset)");
                    await bench.TwoStepSetAsync(sc.Name, sc.Id, sc.Cases, sorts, sargable: false, explain: false);
                    s.AppendLine("(two steps, keyset with the added range condition)");
                    await bench.TwoStepSetAsync(sc.Name, sc.Id, sc.Cases, sorts, sargable: true, explain: sc.Id == scenarios[2].Id);
                }
                else if (name.StartsWith("title", StringComparison.Ordinal))
                {
                    s.AppendLine("(two steps, or-form keyset)");
                    await bench.TwoStepSetAsync(sc.Name, sc.Id, sc.Cases, ["title"], sargable: false, explain: false);
                    s.AppendLine("(two steps, keyset with the added range condition)");
                    await bench.TwoStepSetAsync(sc.Name, sc.Id, sc.Cases, ["title"], sargable: true, explain: sc.Id == scenarios[2].Id);
                }
                else
                {
                    foreach (var (fname, filter) in new (string, Filter)[] { ("no filter", new Filter(null, false)), ("search 'case 1' (common)", new Filter("case 1", false)), ("unread", new Filter(null, true)) })
                    {
                        await bench.FlagsAsync($"{sc.Name}, {fname}", sc.Id, filter, explain: sc.Id != scenarios[1].Id && fname == "no filter");
                    }
                }
            }
        }

        foreach (var index in new[] { "x_type", "x_acc", "x_site", "x_title", "x_fa", "x_fs", "x_ft" })
        {
            await ExecAsync(connection, $"DROP INDEX {index}");
        }
    }

    private sealed record Filter(string? Search, bool Unread);

    private sealed class Row
    {
        public Guid Id { get; init; }

        public string Title { get; init; } = "";

        public string TitleKey { get; init; } = "";

        public string TypeKey { get; init; } = "";

        public string AccessionKey { get; init; } = "";

        public string SiteKey { get; init; } = "";

        public string? Subtitle { get; init; }

        public string? AccessionNo { get; init; }

        public string? CaseType { get; init; }

        public string? BodySiteCode { get; init; }

        public CaseState State { get; init; }

        public DateTimeOffset Entered { get; init; }

        public DateTimeOffset Activity { get; init; }

        public Guid OwnerId { get; init; }

        public Guid GroupId { get; init; }

        public bool CanOpen { get; init; }

        public bool IsNew { get; init; }

        public int NewComments { get; init; }

        public int ImageCount { get; init; }

        public int CommentCount { get; init; }
    }

    private sealed class SenderRow
    {
        public Row Row { get; init; } = null!;

        public string SenderKey { get; init; } = "";
    }

    private static IQueryable<Case> Published(AppDbContext db, Actor actor, Guid groupId) =>
        ContentAccess.VisibleCases(db, actor).Where(c => c.GroupId == groupId).Where(c => c.State == CaseState.Published);

    private static IQueryable<Case> Filtered(AppDbContext db, Actor actor, Guid groupId, Filter filter, DateTimeOffset now)
    {
        var cases = Published(db, actor, groupId);
        if (filter.Unread)
        {
            cases = CaseReadState.Unread(db, cases, actor.UserId, now, CaseListSettings.Default);
        }

        if (filter.Search is { } search)
        {
            var term = search.ToLowerInvariant();
            cases = cases.Where(c => c.Title.ToLower().Contains(term)
                || (c.Content.Subtitle != null && c.Content.Subtitle.ToLower().Contains(term))
                || (c.Content.Description != null && c.Content.Description.ToLower().Contains(term)));
        }

        return cases;
    }

    private static IQueryable<Row> Rows(AppDbContext db, Actor actor, IQueryable<Case> cases, DateTimeOffset now, bool counts)
    {
        var userId = actor.UserId;
        var settings = CaseListSettings.Default;
        var viewable = ContentAccess.ViewableCases(db, actor);
        var comments = ContentAccess.VisibleComments(db, userId, now).Where(m => m.RemovedOn == null);
        var fresh = CaseReadState.NewComments(db, userId, now, settings);
        var newCases = db.Cases.Where(CaseReadState.IsNew(db, userId, now, settings));
        if (!counts)
        {
            return cases.Select(c => new Row
            {
                Id = c.Id,
                Title = c.Title,
                TitleKey = c.Title.ToUpper(),
                TypeKey = c.Content.CaseType ?? "",
                AccessionKey = c.Content.AccessionNo ?? "",
                SiteKey = c.Content.BodySiteCode ?? "",
                Subtitle = c.Content.Subtitle,
                AccessionNo = c.Content.AccessionNo,
                CaseType = c.Content.CaseType,
                BodySiteCode = c.Content.BodySiteCode,
                State = c.State,
                Entered = c.EnteredOn,
                Activity = comments.Where(m => m.CaseId == c.Id).Max(m => (DateTimeOffset?)m.PostedOn) ?? c.EnteredOn,
                OwnerId = c.OwnerId,
                GroupId = c.GroupId,
                CanOpen = viewable.Any(v => v.Id == c.Id),
                IsNew = newCases.Any(n => n.Id == c.Id),
                NewComments = fresh.Count(m => m.CaseId == c.Id),
            });
        }

        return cases.Select(c => new Row
        {
            Id = c.Id,
            Title = c.Title,
            TitleKey = c.Title.ToUpper(),
            TypeKey = c.Content.CaseType ?? "",
            AccessionKey = c.Content.AccessionNo ?? "",
            SiteKey = c.Content.BodySiteCode ?? "",
            Subtitle = c.Content.Subtitle,
            AccessionNo = c.Content.AccessionNo,
            CaseType = c.Content.CaseType,
            BodySiteCode = c.Content.BodySiteCode,
            State = c.State,
            Entered = c.EnteredOn,
            Activity = comments.Where(m => m.CaseId == c.Id).Max(m => (DateTimeOffset?)m.PostedOn) ?? c.EnteredOn,
            OwnerId = c.OwnerId,
            GroupId = c.GroupId,
            CanOpen = viewable.Any(v => v.Id == c.Id),
            IsNew = newCases.Any(n => n.Id == c.Id),
            NewComments = fresh.Count(m => m.CaseId == c.Id),
            ImageCount = db.CaseDocuments.Count(d => d.CaseId == c.Id && d.Kind == CaseDocumentKind.Image),
            CommentCount = comments.Count(m => m.CaseId == c.Id),
        });
    }

    private static IQueryable<Row> Order(IQueryable<Row> rows, string sort) => sort switch
    {
        "oldest" => rows.OrderBy(r => r.Entered).ThenBy(r => r.Id),
        "activity" => rows.OrderByDescending(r => r.Activity).ThenByDescending(r => r.Id),
        "title" => rows.OrderBy(r => r.TitleKey).ThenBy(r => r.Id),
        "type" => rows.OrderBy(r => r.TypeKey).ThenBy(r => r.Id),
        "accession" => rows.OrderBy(r => r.AccessionKey).ThenBy(r => r.Id),
        "site" => rows.OrderBy(r => r.SiteKey).ThenBy(r => r.Id),
        _ => rows.OrderByDescending(r => r.Entered).ThenByDescending(r => r.Id),
    };

    // sargable adds the plain range (key >= k) the planner can use as an index condition; the or-form alone is only a filter.
    private static IQueryable<Row> Keyset(IQueryable<Row> rows, string sort, (string Key, Guid Id)? cursor, bool sargable = false)
    {
        if (cursor is not var (key, id))
        {
            return rows;
        }

        switch (sort)
        {
            case "title":
                return sargable
                    ? rows.Where(r => r.TitleKey.CompareTo(key) >= 0 && (r.TitleKey.CompareTo(key) > 0 || (r.TitleKey == key && r.Id.CompareTo(id) > 0)))
                    : rows.Where(r => r.TitleKey.CompareTo(key) > 0 || (r.TitleKey == key && r.Id.CompareTo(id) > 0));
            case "type":
                return sargable
                    ? rows.Where(r => r.TypeKey.CompareTo(key) >= 0 && (r.TypeKey.CompareTo(key) > 0 || (r.TypeKey == key && r.Id.CompareTo(id) > 0)))
                    : rows.Where(r => r.TypeKey.CompareTo(key) > 0 || (r.TypeKey == key && r.Id.CompareTo(id) > 0));
            case "accession":
                return sargable
                    ? rows.Where(r => r.AccessionKey.CompareTo(key) >= 0 && (r.AccessionKey.CompareTo(key) > 0 || (r.AccessionKey == key && r.Id.CompareTo(id) > 0)))
                    : rows.Where(r => r.AccessionKey.CompareTo(key) > 0 || (r.AccessionKey == key && r.Id.CompareTo(id) > 0));
            case "site":
                return sargable
                    ? rows.Where(r => r.SiteKey.CompareTo(key) >= 0 && (r.SiteKey.CompareTo(key) > 0 || (r.SiteKey == key && r.Id.CompareTo(id) > 0)))
                    : rows.Where(r => r.SiteKey.CompareTo(key) > 0 || (r.SiteKey == key && r.Id.CompareTo(id) > 0));
            case "oldest":
                var after = Instant(key);
                return sargable
                    ? rows.Where(r => r.Entered >= after && (r.Entered > after || (r.Entered == after && r.Id.CompareTo(id) > 0)))
                    : rows.Where(r => r.Entered > after || (r.Entered == after && r.Id.CompareTo(id) > 0));
            case "activity":
                var before = Instant(key);
                return rows.Where(r => r.Activity < before || (r.Activity == before && r.Id.CompareTo(id) < 0));
            default:
                var older = Instant(key);
                return sargable
                    ? rows.Where(r => r.Entered <= older && (r.Entered < older || (r.Entered == older && r.Id.CompareTo(id) < 0)))
                    : rows.Where(r => r.Entered < older || (r.Entered == older && r.Id.CompareTo(id) < 0));
        }
    }

    private static DateTimeOffset Instant(string ticks) => new(long.Parse(ticks, CultureInfo.InvariantCulture), TimeSpan.Zero);

    private static (string Key, Guid Id) CursorOf(Row row, string sort) => (sort switch
    {
        "title" => row.TitleKey,
        "type" => row.TypeKey,
        "accession" => row.AccessionKey,
        "site" => row.SiteKey,
        "activity" => row.Activity.UtcTicks.ToString(CultureInfo.InvariantCulture),
        _ => row.Entered.UtcTicks.ToString(CultureInfo.InvariantCulture),
    }, row.Id);

    // The sender sort has to reach the account name the list shows (user name, or first and family name when the user name is an address): a join the other sorts do not need.
    private static IQueryable<SenderRow> SenderRows(AppDbContext db, IQueryable<Row> rows) =>
        rows.Join(db.Users, r => r.OwnerId, u => u.Id, (r, u) => new { r, u })
            .GroupJoin(db.UserProfiles, x => x.u.Id, p => p.Id, (x, ps) => new { x.r, x.u, ps })
            .SelectMany(x => x.ps.DefaultIfEmpty(), (x, p) => new SenderRow
            {
                Row = x.r,
                SenderKey = (x.u.UserName != null && x.u.UserName.Contains("@")
                    ? ((p!.Data.FirstName ?? "") + " " + (p.Data.FamilyName ?? "")).Trim()
                    : (x.u.UserName ?? "")).ToUpper(),
            });

    private sealed class Bench(ApiFactory factory, Capture capture, string? connectionString, Actor actor, DateTimeOffset now, StringBuilder summary, StringBuilder plans)
    {
        public StringBuilder Summary => summary;

        public string ConnectionString => connectionString!;

        public async Task HttpAsync(HttpClient client, string label, string url)
        {
            var times = new List<double>();
            for (var run = 0; run < 3; run++)
            {
                var watch = Stopwatch.StartNew();
                (await client.GetAsync(url, Ct)).EnsureSuccessStatusCode();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            summary.AppendLine(CultureInfo.InvariantCulture, $"{label}: HTTP {times[1]:F0} / {times[2]:F0} ms");
        }

        public async Task<(string Key, Guid Id)?> CursorAtAsync(Guid groupId, string sort, int position)
        {
            if (sort == "sender")
            {
                return await factory.WithDbContextAsync(async db =>
                {
                    var rows = SenderRows(db, Rows(db, actor, Filtered(db, actor, groupId, new Filter(null, false), now), now, false));
                    var at = await rows.OrderBy(r => r.SenderKey).ThenBy(r => r.Row.Id).Skip(position).Take(1).AsNoTracking().ToListAsync(Ct);
                    return at.Count == 0 ? ((string, Guid)?)null : (at[0].SenderKey, at[0].Row.Id);
                });
            }

            return await factory.WithDbContextAsync(async db =>
            {
                var rows = Rows(db, actor, Filtered(db, actor, groupId, new Filter(null, false), now), now, false);
                var at = await Order(rows, sort).Skip(position).Take(1).AsNoTracking().ToListAsync(Ct);
                return at.Count == 0 ? ((string, Guid)?)null : CursorOf(at[0], sort);
            });
        }

        // The handler's three queries per page: the group's unread count, the total of the filtered scope, the page (26 rows).
        public Task PageAsync(string label, Guid groupId, string sort, Filter filter, (string Key, Guid Id)? cursor, int skip, bool explain) =>
            MeasureAsync(label, explain, async db =>
            {
                var published = Published(db, actor, groupId);
                _ = await CaseReadState.Unread(db, published, actor.UserId, now, CaseListSettings.Default).CountAsync(Ct);
                var cases = Filtered(db, actor, groupId, filter, now);
                _ = await cases.CountAsync(Ct);
                var rows = Rows(db, actor, cases, now, false);
                if (sort == "sender")
                {
                    var sender = SenderRows(db, rows);
                    if (cursor is var (key, id))
                    {
                        sender = sender.Where(r => r.SenderKey.CompareTo(key) > 0 || (r.SenderKey == key && r.Row.Id.CompareTo(id) > 0));
                    }

                    _ = await sender.OrderBy(r => r.SenderKey).ThenBy(r => r.Row.Id).Skip(skip).Take(26).AsNoTracking().ToListAsync(Ct);
                    return;
                }

                _ = await Order(Keyset(rows, sort, cursor), sort).Skip(skip).Take(26).AsNoTracking().ToListAsync(Ct);
            });

        // The page in two steps: a narrow query (ids and the one sort key; nothing else from the content json) sorts and limits, then the 25 rows are read by id, with both counts.
        public Task TwoStepAsync(string label, Guid groupId, string sort, Filter filter, (string Key, Guid Id)? cursor, bool sargable, bool explain) =>
            MeasureAsync(label, explain, async db =>
            {
                var published = Published(db, actor, groupId);
                _ = await CaseReadState.Unread(db, published, actor.UserId, now, CaseListSettings.Default).CountAsync(Ct);
                var cases = Filtered(db, actor, groupId, filter, now);
                _ = await cases.CountAsync(Ct);
                var narrow = Rows(db, actor, cases, now, false);
                List<Guid> ids;
                if (sort == "sender")
                {
                    var sender = SenderRows(db, narrow);
                    if (cursor is var (skey, sid))
                    {
                        sender = sender.Where(r => r.SenderKey.CompareTo(skey) > 0 || (r.SenderKey == skey && r.Row.Id.CompareTo(sid) > 0));
                    }

                    ids = (await sender.OrderBy(r => r.SenderKey).ThenBy(r => r.Row.Id).Take(26).Select(r => new { r.Row.Id, r.SenderKey }).ToListAsync(Ct)).Select(r => r.Id).ToList();
                }
                else
                {
                    var ordered = Order(Keyset(narrow, sort, cursor, sargable), sort).Take(26);
                    ids = sort switch
                    {
                        "title" => (await ordered.Select(r => new { r.Id, r.TitleKey }).ToListAsync(Ct)).Select(r => r.Id).ToList(),
                        "type" => (await ordered.Select(r => new { r.Id, r.TypeKey }).ToListAsync(Ct)).Select(r => r.Id).ToList(),
                        "accession" => (await ordered.Select(r => new { r.Id, r.AccessionKey }).ToListAsync(Ct)).Select(r => r.Id).ToList(),
                        "site" => (await ordered.Select(r => new { r.Id, r.SiteKey }).ToListAsync(Ct)).Select(r => r.Id).ToList(),
                        "activity" => (await ordered.Select(r => new { r.Id, r.Activity }).ToListAsync(Ct)).Select(r => r.Id).ToList(),
                        _ => (await ordered.Select(r => new { r.Id, r.Entered }).ToListAsync(Ct)).Select(r => r.Id).ToList(),
                    };
                }

                _ = await Rows(db, actor, db.Cases.Where(c => ids.Contains(c.Id)), now, false).AsNoTracking().ToListAsync(Ct);
                _ = await db.CaseDocuments.Where(d => ids.Contains(d.CaseId) && d.Kind == CaseDocumentKind.Image).GroupBy(d => d.CaseId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct);
                _ = await ContentAccess.VisibleComments(db, actor.UserId, now).Where(m => m.RemovedOn == null && ids.Contains(m.CaseId)).GroupBy(m => m.CaseId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct);
            });

        public async Task TwoStepSetAsync(string name, Guid groupId, int cases, string[] sorts, bool sargable, bool explain)
        {
            foreach (var sort in sorts)
            {
                await TwoStepAsync($"{name}, {sort}, page 1", groupId, sort, new Filter(null, false), null, sargable, explain);
                var cursor = await CursorAtAsync(groupId, sort, cases * 6 / 10);
                await TwoStepAsync($"{name}, {sort}, keyset after position {cases * 6 / 10}", groupId, sort, new Filter(null, false), cursor, sargable, explain);
            }
        }

        public async Task FlagsAsync(string label, Guid groupId, Filter filter, bool explain)
        {
            await MeasureAsync($"{label}: (0) the total count alone, for reference", false, async db => _ = await Filtered(db, actor, groupId, filter, now).CountAsync(Ct));
            await MeasureAsync($"{label}: (a) 3 x Any", explain, async db =>
            {
                var cases = Filtered(db, actor, groupId, filter, now);
                _ = await cases.AnyAsync(c => c.Content.AccessionNo != null, Ct);
                _ = await cases.AnyAsync(c => c.Content.BodySiteCode != null, Ct);
                _ = await cases.AnyAsync(c => c.Content.CaseType != null, Ct);
            });
            await MeasureAsync($"{label}: (b) one query, 3 counts", explain, async db =>
            {
                var cases = Filtered(db, actor, groupId, filter, now);
                _ = await cases.GroupBy(c => 1).Select(g => new
                {
                    A = g.Count(c => c.Content.AccessionNo != null),
                    S = g.Count(c => c.Content.BodySiteCode != null),
                    T = g.Count(c => c.Content.CaseType != null),
                }).ToListAsync(Ct);
            });
            await MeasureAsync($"{label}: (c) total and 3 flags in one query", explain, async db =>
            {
                var cases = Filtered(db, actor, groupId, filter, now);
                _ = await cases.GroupBy(c => 1).Select(g => new
                {
                    Total = g.Count(),
                    A = g.Count(c => c.Content.AccessionNo != null),
                    S = g.Count(c => c.Content.BodySiteCode != null),
                    T = g.Count(c => c.Content.CaseType != null),
                }).ToListAsync(Ct);
            });
        }

        public async Task CountsAsync(Guid groupId)
        {
            var ids = await factory.WithDbContextAsync(db => Order(Rows(db, actor, Filtered(db, actor, groupId, new Filter(null, false), now), now, false), "newest").Take(25).Select(r => r.Id).ToListAsync(Ct));
            summary.AppendLine(CultureInfo.InvariantCulture, $"(page of {ids.Count} case ids taken)");
            await PageAsync("page query without the counts (reference)", groupId, "newest", new Filter(null, false), null, 0, explain: false);
            await MeasureAsync("page query with both counts as correlated subqueries in the projection (u,t unchanged, p carries the counts)", true, async db =>
            {
                var cases = Filtered(db, actor, groupId, new Filter(null, false), now);
                _ = await Order(Rows(db, actor, cases, now, true), "newest").Take(26).AsNoTracking().ToListAsync(Ct);
            });
            await MeasureAsync("images, one grouped query for the page's ids (case_documents, kind Image)", true, async db =>
                _ = await db.CaseDocuments.Where(d => ids.Contains(d.CaseId) && d.Kind == CaseDocumentKind.Image).GroupBy(d => d.CaseId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct));
            await MeasureAsync("images, one grouped query for the page's ids (case_images only)", true, async db =>
                _ = await db.CaseImages.Where(i => ids.Contains(i.CaseId)).GroupBy(i => i.CaseId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct));
            await MeasureAsync("comments, one grouped query for the page's ids (VisibleComments, not removed)", true, async db =>
                _ = await ContentAccess.VisibleComments(db, actor.UserId, now).Where(m => m.RemovedOn == null && ids.Contains(m.CaseId)).GroupBy(m => m.CaseId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct));
            await MeasureAsync("images + comments, two grouped queries together (the recommended shape)", false, async db =>
            {
                _ = await db.CaseDocuments.Where(d => ids.Contains(d.CaseId) && d.Kind == CaseDocumentKind.Image).GroupBy(d => d.CaseId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct);
                _ = await ContentAccess.VisibleComments(db, actor.UserId, now).Where(m => m.RemovedOn == null && ids.Contains(m.CaseId)).GroupBy(m => m.CaseId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct);
            });

            var catalog = factory.Services.GetRequiredService<iPath.Application.ValueSets.IValueSetCatalog>();
            var codes = Enumerable.Range(0, 25).Select(i => $"C{i:00}.{i % 10}").ToList();
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < 1_000; i++)
            {
                _ = catalog.Titles(iPath.Domain.Common.ValueSetIds.Effective(iPath.Domain.Common.ValueSetKind.Topography, null, null), codes, "en");
            }

            summary.AppendLine(CultureInfo.InvariantCulture, $"body-site display: IValueSetCatalog.Titles for 25 codes, in memory, {watch.Elapsed.TotalMilliseconds / 1_000:F4} ms per call (test fixture catalog; the real topography set is a dictionary of about 2,000 codes, same cost); no database access");
        }

        public async Task SqliteIndexAsync((string Name, Guid Id, int Cases)[] scenarios)
        {
            var path = await factory.WithDbContextAsync(db => Task.FromResult(new SqliteConnectionStringBuilder(db.Database.GetConnectionString()!).DataSource));
            await using var connection = new SqliteConnection($"Data Source={path}");
            await connection.OpenAsync(Ct);
            var sc = scenarios[2];
            await ExecAsync(connection, "CREATE INDEX x_acc ON cases (group_id, (COALESCE(json_extract(content, '$.AccessionNo'), '')), id)");
            await ExecAsync(connection, "ANALYZE");
            await PageAsync($"{sc.Name}, accession, page 1 (with expression index)", sc.Id, "accession", new Filter(null, false), null, 0, explain: false);
            await ExecAsync(connection, "DROP INDEX x_acc");
        }

        private async Task MeasureAsync(string label, bool explain, Func<AppDbContext, Task> body)
        {
            var wall = new List<double>();
            var sql = new List<List<double>>();
            for (var run = 0; run < 3; run++)
            {
                capture.Commands.Clear();
                var watch = Stopwatch.StartNew();
                await factory.WithDbContextAsync(async db =>
                {
                    await body(db);
                    return 0;
                });
                wall.Add(watch.Elapsed.TotalMilliseconds);
                sql.Add(capture.Commands.OrderBy(c => c.Sequence).Select(c => c.Elapsed.TotalMilliseconds).ToList());
            }

            summary.AppendLine(CultureInfo.InvariantCulture, $"{label}: wall {wall[1]:F0} / {wall[2]:F0} ms; SQL (run 3) {string.Join(" + ", sql[2].Select(x => x.ToString("F0", CultureInfo.InvariantCulture)))} = {sql[2].Sum():F0} ms");
            if (explain && connectionString is not null)
            {
                foreach (var command in capture.Commands.OrderByDescending(c => c.Elapsed).Take(2).Where(c => c.Elapsed > TimeSpan.FromMilliseconds(10)))
                {
                    plans.AppendLine(CultureInfo.InvariantCulture, $"-- {label}: command of {command.Elapsed.TotalMilliseconds:F0} ms").AppendLine(command.Sql);
                    plans.AppendLine(await ExplainAsync(connectionString, command));
                }
            }
        }
    }

    private static async Task SeedPostgresAsync(NpgsqlConnection c, List<(Guid Id, int Cases, bool Imported)> groups, Scene scene, DateTimeOffset now)
    {
        await ExecAsync(c, "create temp table seed_groups(gid uuid, n int, allimp bool)");
        foreach (var (id, count, imported) in groups)
        {
            await ExecAsync(c, "insert into seed_groups values (@g, @n, @i)", ("g", id), ("n", count), ("i", imported));
        }

        await CopyAsync(c, "users", scene.Sender, "(select k from generate_series(1, 300) k) d", new Dictionary<string, string>
        {
            ["id"] = "gen_random_uuid()",
            ["user_name"] = "case when d.k % 3 = 0 then 'sender' || d.k || '@example.org' else 'sender' || d.k end",
            ["normalized_user_name"] = "upper(case when d.k % 3 = 0 then 'sender' || d.k || '@example.org' else 'sender' || d.k end)",
            ["email"] = "'sender' || d.k || '@mail.test'",
            ["normalized_email"] = "upper('sender' || d.k || '@mail.test')",
        });
        await ExecAsync(c, "create temp table seed_owners as select row_number() over (order by id) as n, id from users where user_name like 'sender%' and user_name <> 'volsender' and user_name <> 'volsender2'");
        await ExecAsync(c, "insert into user_profiles (id, created_by, created_on, modified_by, modified_on, data) select id, 'seed', now(), 'seed', now(), jsonb_build_object('FirstName', 'First' || n, 'FamilyName', 'Family' || ((n * 7) % 300), 'InAppMessagesBlocked', false, 'IsConsultant', false) from seed_owners");

        await ExecAsync(c, "create temp table seed_pool as select g as n, (select string_agg(md5(random()::text || g || k), ' ') from generate_series(1, 100) k) as t3, (select string_agg(md5(random()::text || g || k), ' ') from generate_series(1, 240) k) as t8, (select string_agg(md5(random()::text || g || k), ' ') from generate_series(1, 400) k) as tl from generate_series(0, 63) g");
        await ExecAsync(c, $"""
            create temp table seed_cases as
            select gen_random_uuid() as id, q.gid, q.i, q.entered, q.blind, q.imp,
                   (select id from seed_owners where n = q.oi) as owner,
                   jsonb_strip_nulls(jsonb_build_object(
                     'DescriptionFormat', case when q.imp and q.r0 < 0.5 then 'LegacyHtml' else 'Plain' end,
                     'Description', {(BigContent ? "case when q.r5 < 0.5 then p.t3 else p.t8 end" : $"left(p.tl, {RealisticLength})")},
                     'LegacyType', case when q.imp then 'Session ' || (q.i % 50) else null end,
                     'Subtitle', case when q.r1 < 0.6 then 'Subtitle of case ' || q.i else null end,
                     'AccessionNo', case when not q.imp and q.r2 < 0.9 then 'S' || (2015 + (q.i % 10)) || '-' || lpad(((q.r2 * 1000000)::int % 100000)::text, 5, '0') else null end,
                     'CaseType', case when not q.imp and q.r3 < 0.8 then (array['Histology','Cytology','Autopsy','Frozen section','Consult','Dermatopathology','Haematopathology','Other'])[1 + (q.r3 * 100)::int % 8] else null end,
                     'BodySiteCode', case when not q.imp and q.r4 < 0.7 then 'C' || lpad(((q.r4 * 1000)::int % 80)::text, 2, '0') || '.' || ((q.r4 * 10000)::int % 10) else null end)) as content
            from (select g.gid, i, (@now::timestamptz - (case when random() < 0.03 then random() * 30 else 30 + random() * 3600 end) * interval '1 day') as entered,
                         random() < 0.15 as blind, (g.allimp or random() < 0.6) as imp, random() as r0, random() as r1, random() as r2, random() as r3, random() as r4, random() as r5,
                         (random() * 63)::int as pn, 1 + floor(random() * 300)::int as oi
                  from seed_groups g, lateral generate_series(1, g.n) i) q
            join seed_pool p on p.n = q.pn
            """, ("now", now));
        await CopyAsync(c, "cases", scene.SampleCase, "(select * from seed_cases) d", new Dictionary<string, string>
        {
            ["id"] = "d.id",
            ["group_id"] = "d.gid",
            ["owner_id"] = "d.owner",
            ["entered_on"] = "d.entered",
            ["published_on"] = "d.entered",
            ["legacy_id"] = "null",
            ["comments_hidden_until_own_comment"] = "d.blind",
            ["title"] = "'Case ' || d.i",
            ["content"] = "d.content",
        });

        var seeded = "c.group_id in (select gid from seed_groups)";
        await CopyAsync(c, "comments", scene.SampleComment, $"""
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
            ("now", now), ("r", scene.ReaderId), ("s1", scene.Sender), ("s2", scene.Sender2));

        var visitSample = (Guid)(await ScalarAsync(c, "select id from case_visits limit 1"))!;
        foreach (var (user, share) in new[] { (scene.ReaderId, 0.6), (scene.Sender, 0.3) })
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

        await ExecAsync(c, $"create temp table seed_docs as select gen_random_uuid() as id, c.id as case_id, k from cases c cross join lateral generate_series(1, ({(Quick ? 3 : 24)} * random())::int) k where {seeded}");
        await CopyAsync(c, "case_documents", scene.SampleDocument, "(select * from seed_docs) d", new Dictionary<string, string>
        {
            ["id"] = "d.id",
            ["case_id"] = "d.case_id",
            ["sort_order"] = "d.k",
            ["legacy_id"] = "null",
            ["parent_id"] = "null",
        });
        await CopyAsync(c, "case_images", scene.SampleDocument, "(select * from seed_docs) d", new Dictionary<string, string>
        {
            ["id"] = "d.id",
            ["case_id"] = "d.case_id",
            ["blob_key"] = "'seed/' || d.id",
        });
    }

    private static async Task SeedSqliteAsync(SqliteConnection c, List<(Guid Id, int Cases, bool Imported)> groups, Scene scene, DateTimeOffset now)
    {
        var nowText = now.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        const string uuid = "upper(substr(h,1,8) || '-' || substr(h,9,4) || '-' || substr(h,13,4) || '-' || substr(h,17,4) || '-' || substr(h,21,12))";
        await ExecAsync(c, "create temp table seed_groups(gid text, n int, allimp int)");
        foreach (var (id, count, imported) in groups)
        {
            await ExecAsync(c, "insert into seed_groups values (@g, @n, @i)", ("g", id.ToString().ToUpperInvariant()), ("n", count), ("i", imported ? 1 : 0));
        }

        await ExecAsync(c, "create temp table nums(i integer primary key)");
        await ExecAsync(c, "with recursive s(i) as (select 1 union all select i + 1 from s where i < 30000) insert into nums select i from s");
        await CopyAsync(c, "users", scene.Sender, "(select i as k, lower(hex(randomblob(16))) as h from nums where i <= 300) d", new Dictionary<string, string>
        {
            ["id"] = uuid.Replace("h,", "d.h,"),
            ["user_name"] = "case when d.k % 3 = 0 then 'sender' || d.k || '@example.org' else 'sender' || d.k end",
            ["normalized_user_name"] = "upper(case when d.k % 3 = 0 then 'sender' || d.k || '@example.org' else 'sender' || d.k end)",
            ["email"] = "'sender' || d.k || '@mail.test'",
            ["normalized_email"] = "upper('sender' || d.k || '@mail.test')",
        });
        await ExecAsync(c, "create temp table seed_owners as select row_number() over (order by id) as n, id from users where user_name like 'sender%' and user_name <> 'volsender' and user_name <> 'volsender2'");
        await ExecAsync(c, "insert into user_profiles (id, created_by, created_on, modified_by, modified_on, data) select id, 'seed', @now, 'seed', @now, json_object('FirstName', 'First' || n, 'FamilyName', 'Family' || ((n * 7) % 300), 'InAppMessagesBlocked', json('false'), 'IsConsultant', json('false')) from seed_owners", ("now", nowText + ".0000000+00:00"));
        await ExecAsync(c, "create temp table seed_pool as select i - 1 as n, hex(randomblob(1500)) as t3, hex(randomblob(4000)) as t8 from nums where i <= 64");
        await ExecAsync(c, """
            create temp table seed_base as
            select g.gid, s.i, hex(randomblob(16)) as h,
                   strftime('%Y-%m-%d %H:%M:%S', @now, '-' || (case when abs(random()) % 1000 < 30 then (abs(random()) % 30000) / 1000.0 else 30 + (abs(random()) % 3600000) / 1000.0 end) || ' days') || '.0000000+00:00' as entered,
                   abs(random()) % 1000 < 150 as blind, (g.allimp = 1 or abs(random()) % 1000 < 600) as imp,
                   (abs(random()) % 1000) / 1000.0 as r0, (abs(random()) % 1000) / 1000.0 as r1, (abs(random()) % 1000) / 1000.0 as r2,
                   (abs(random()) % 1000) / 1000.0 as r3, (abs(random()) % 1000) / 1000.0 as r4, (abs(random()) % 1000) / 1000.0 as r5,
                   abs(random()) % 64 as pn, 1 + abs(random()) % 300 as oi
            from seed_groups g join nums s on s.i <= g.n
            """, ("now", nowText));
        await ExecAsync(c, $"""
            create temp table seed_cases as
            select {uuid} as id, gid, i, entered, blind, imp, (select o.id from seed_owners o where o.n = b.oi) as owner, r0, r1, r2, r3, r4, r5, pn
            from seed_base b
            """);
        await ExecAsync(c, """
            create temp table seed_cases2 as
            select q.id, q.gid, q.i, q.entered, q.blind, q.owner,
                   json_object(
                     'DescriptionFormat', case when q.imp and q.r0 < 0.5 then 'LegacyHtml' else 'Plain' end,
                     'Description', case when q.r5 < 0.5 then p.t3 else p.t8 end,
                     'LegacyType', case when q.imp then 'Session ' || (q.i % 50) else null end,
                     'Subtitle', case when q.r1 < 0.6 then 'Subtitle of case ' || q.i else null end,
                     'AccessionNo', case when not q.imp and q.r2 < 0.9 then 'S' || (2015 + (q.i % 10)) || '-' || substr('00000' || cast(q.r2 * 1000000 as int) % 100000, -5) else null end,
                     'CaseType', case when not q.imp and q.r3 < 0.8 then (case cast(q.r3 * 100 as int) % 8 when 0 then 'Histology' when 1 then 'Cytology' when 2 then 'Autopsy' when 3 then 'Frozen section' when 4 then 'Consult' when 5 then 'Dermatopathology' when 6 then 'Haematopathology' else 'Other' end) else null end,
                     'BodySiteCode', case when not q.imp and q.r4 < 0.7 then 'C' || substr('0' || cast(q.r4 * 1000 as int) % 80, -2) || '.' || (cast(q.r4 * 10000 as int) % 10) else null end) as content
            from seed_cases q join seed_pool p on p.n = q.pn
            """);
        await CopyAsync(c, "cases", scene.SampleCase, "(select * from seed_cases2) d", new Dictionary<string, string>
        {
            ["id"] = "d.id",
            ["group_id"] = "d.gid",
            ["owner_id"] = "d.owner",
            ["entered_on"] = "d.entered",
            ["published_on"] = "d.entered",
            ["legacy_id"] = "null",
            ["comments_hidden_until_own_comment"] = "d.blind",
            ["title"] = "'Case ' || d.i",
            ["content"] = "d.content",
        });

        var seeded = "c.group_id in (select gid from seed_groups)";
        await CopyAsync(c, "comments", scene.SampleComment, $"""
            (select c.id as case_id, min(strftime('%Y-%m-%d %H:%M:%S', substr(c.entered_on, 1, 19), '+' || ((abs(random()) % 30000) / 1000.0) || ' days'), @now) || '.0000000+00:00' as posted,
                    case when abs(random()) % 100 < 5 then @r when abs(random()) % 100 < 50 then @s1 else @s2 end as author, lower(hex(randomblob(16))) as h
             from cases c join nums k on k.i <= 5 where {seeded} and abs(random()) % 100 < 53) d
            """,
            new Dictionary<string, string>
            {
                ["id"] = uuid.Replace("h,", "d.h,"),
                ["case_id"] = "d.case_id",
                ["author_id"] = "d.author",
                ["posted_on"] = "d.posted",
                ["editable_until"] = "d.posted",
                ["legacy_id"] = "null",
            },
            ("now", nowText), ("r", scene.ReaderId.ToString().ToUpperInvariant()), ("s1", scene.Sender.ToString().ToUpperInvariant()), ("s2", scene.Sender2.ToString().ToUpperInvariant()));

        var visitSample = (string)(await ScalarAsync(c, "select id from case_visits limit 1"))!;
        foreach (var (user, share) in new[] { (scene.ReaderId, 60), (scene.Sender, 30) })
        {
            await CopyAsync(c, "case_visits", visitSample, $"""
                (select c.id as case_id, min(strftime('%Y-%m-%d %H:%M:%S', substr(c.published_on, 1, 19), '+1 days'), @now) || '.0000000+00:00' as visited, lower(hex(randomblob(16))) as h
                 from cases c where {seeded} and abs(random()) % 100 < {share}) d
                """,
                new Dictionary<string, string>
                {
                    ["id"] = uuid.Replace("h,", "d.h,"),
                    ["user_id"] = "@u",
                    ["case_id"] = "d.case_id",
                    ["last_visited_on"] = "d.visited",
                },
                ("now", nowText), ("u", user.ToString().ToUpperInvariant()));
        }

        await ExecAsync(c, $"create temp table seed_docs as select {uuid} as id, case_id, k from (select c.id as case_id, k.i as k, lower(hex(randomblob(16))) as h from cases c join nums k on k.i <= abs(random()) % {(Quick ? 3 : 9)} where {seeded})");
        await CopyAsync(c, "case_documents", scene.SampleDocument.ToString().ToUpperInvariant(), "(select * from seed_docs) d", new Dictionary<string, string>
        {
            ["id"] = "d.id",
            ["case_id"] = "d.case_id",
            ["sort_order"] = "d.k",
            ["legacy_id"] = "null",
            ["parent_id"] = "null",
        });
        await CopyAsync(c, "case_images", scene.SampleDocument.ToString().ToUpperInvariant(), "(select * from seed_docs) d", new Dictionary<string, string>
        {
            ["id"] = "d.id",
            ["case_id"] = "d.case_id",
            ["blob_key"] = "'seed/' || d.id",
        });
    }

    private static async Task<string> DescribeAsync(NpgsqlConnection c)
    {
        var text = new StringBuilder();
        foreach (var table in new[] { "cases", "comments", "case_visits", "case_documents", "case_images", "users" })
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{table}: {await ScalarAsync(c, $"select count(*) from {table}")} rows, heap {await ScalarAsync(c, $"select pg_size_pretty(pg_relation_size('{table}'))")}, toast {await ScalarAsync(c, $"select pg_size_pretty(coalesce(pg_total_relation_size(reltoastrelid), 0)) from pg_class where relname = '{table}'")}, indexes {await ScalarAsync(c, $"select pg_size_pretty(pg_indexes_size('{table}'))")}");
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"stored content size (pg_column_size): avg / median / p90 / p99 / max / count over 2 KB: {await ScalarAsync(c, "select avg(s)::int || ' / ' || percentile_disc(0.5) within group (order by s) || ' / ' || percentile_disc(0.9) within group (order by s) || ' / ' || percentile_disc(0.99) within group (order by s) || ' / ' || max(s) || ' / ' || count(*) filter (where s > 2000) || ' (' || round(100.0 * count(*) filter (where s > 2000) / count(*), 2) || ' %)' from (select pg_column_size(content) s from cases) x")}");
        text.AppendLine(CultureInfo.InvariantCulture, $"content keys as stored: {await ScalarAsync(c, "select string_agg(distinct k, ', ') from cases, jsonb_object_keys(content) k")}");
        text.AppendLine(CultureInfo.InvariantCulture, $"cases with accession / body site / type: {await ScalarAsync(c, "select count(*) filter (where content ->> 'AccessionNo' is not null) || ' / ' || count(*) filter (where content ->> 'BodySiteCode' is not null) || ' / ' || count(*) filter (where content ->> 'CaseType' is not null) from cases")}; average content size {await ScalarAsync(c, "select avg(pg_column_size(content))::int from cases")} bytes stored, {await ScalarAsync(c, "select avg(octet_length(content::text))::int from cases")} bytes as text");
        return text.ToString();
    }


    private static readonly string[] SnakeNames =
    [
        "normalized_user_name", "normalized_email", "user_name", "user_profiles", "case_visits", "case_documents", "case_images", "group_id", "entered_on", "published_on",
        "case_id", "created_by", "created_on", "modified_by", "modified_on", "last_visited_on", "sort_order", "posted_on", "editable_until", "blob_key", "legacy_id",
        "parent_id", "owner_id", "author_id", "user_id", "comments_hidden_until_own_comment",
    ];

    private static string Pascal(string snake) => string.Concat(snake.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private static string Fix(DbConnection c, string sql)
    {
        if (c is not SqliteConnection)
        {
            return sql;
        }

        foreach (var name in SnakeNames)
        {
            sql = System.Text.RegularExpressions.Regex.Replace(sql, $@"(?<![A-Za-z_]){name}(?![A-Za-z_])", Pascal(name));
        }

        return System.Text.RegularExpressions.Regex.Replace(sql, @"(?<![A-Za-z_])users(?![A-Za-z_])", "Users");
    }

    private static async Task CopyAsync(DbConnection c, string table, object sampleId, string driver, Dictionary<string, string> overrides, params (string Name, object Value)[] parameters)
    {
        var columns = new List<string>();
        if (c is SqliteConnection)
        {
            table = Pascal(table);
            overrides = overrides.ToDictionary(kv => Pascal(kv.Key), kv => kv.Value);
        }

        var columnSql = c is SqliteConnection
            ? $"select name from pragma_table_info('{table}') order by cid"
            : $"select column_name from information_schema.columns where table_name = '{table}' and table_schema = current_schema() order by ordinal_position";
        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = columnSql;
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

    private static async Task ExecAsync(DbConnection c, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = Fix(c, sql);
        cmd.CommandTimeout = 3600;
        foreach (var (name, value) in parameters)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            cmd.Parameters.Add(parameter);
        }

        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(DbConnection c, string sql)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = Fix(c, sql);
        return await cmd.ExecuteScalarAsync(Ct);
    }

    private static async Task<string> ExplainAsync(string connectionString, Capture.Recorded command)
    {
        await using var c = new NpgsqlConnection(connectionString);
        await c.OpenAsync(Ct);
        await using (var off = new NpgsqlCommand("SET jit = off", c))
        {
            await off.ExecuteNonQueryAsync(Ct);
        }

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
        private int _sequence;

        public sealed record Recorded(int Sequence, string Sql, NpgsqlParameter[] Parameters, TimeSpan Elapsed);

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
                var parameters = command is NpgsqlCommand ? command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToArray() : [];
                Commands.Add(new Recorded(Interlocked.Increment(ref _sequence), command.CommandText, parameters, eventData.Duration));
            }
        }
    }
}
