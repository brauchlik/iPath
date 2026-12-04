using System.Diagnostics;
using System.Globalization;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Audit;
using iPath.Application.Accounts;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// IMPORT-PRIVACY1: the legacy import never shows a user name, an address, a group or community name or a case title: not on the
// console, not in the report file, not in a log line, not in the run log stored in the database, not in an audit entry. Only legacy
// ids, reason codes and counts. The fake data carries sentinels (a token in every name, address, title and text); each channel is
// captured whole and the sentinels are asserted ABSENT, so a format string that brings one back fails these tests.
internal static class ImportPrivacyData
{
    // Every fake value carries the token at its start, in its middle and at its end (Mark), so a leaked prefix, fragment or suffix
    // still fails; every profile field of the row the importer reads has one.
    public sealed record Fakes(
        string Token,
        LegacyRow First,
        LegacyRow DuplicateEmail,
        LegacyRow DuplicateUserName,
        LegacyRow InvalidEmail,
        LegacyRow SameUserNameAsAccount,
        LegacyRow SameEmailAsAccount,
        LegacyRow AccentWith,
        LegacyRow AccentWithout,
        LegacyRow OddDenyValue,
        LegacyRow BanReason,
        LegacyRow SuspiciousName,
        TestAccount Native)
    {
        public IEnumerable<LegacyRow> Rows =>
            [First, DuplicateEmail, DuplicateUserName, InvalidEmail, SameUserNameAsAccount, SameEmailAsAccount, AccentWith, AccentWithout, OddDenyValue, BanReason, SuspiciousName];

        // Everything personal that is in the fake rows and the account: the token itself, the domain, and every value whole.
        public IReadOnlyList<string> Sentinels() =>
            [
                Token,
                "zqx",
                "example.org",
                .. Rows.SelectMany(r => new[]
                    {
                        r.Email, r.UserName, r.FirstName, r.FamilyName, r.City, r.DenyReason, r.DenyValue,
                        r.Institute, r.Phone, r.Street, r.Zip, r.Country, r.Specialisation, r.Title, r.Subspecialisation, r.Qualification, r.Position,
                    })
                    .Concat(new[] { Native.Email, Native.UserName })
                    .Where(v => !string.IsNullOrEmpty(v))
                    .SelectMany(v => new[] { v!, v!.Split('@')[0] }),
            ];
    }

    public static string NewToken() => Guid.NewGuid().ToString("N")[..12];

    // The sentinel at the start (Zqx + token), in the middle (Zqx inside the label) and at the end (token + Zqx): a cut of the front, of
    // the back or of a part still carries "zqx", and the whole token when it is long enough.
    public static string Mark(string token, string label)
    {
        var half = label.Length / 2;
        return $"Zqx{token}{label[..half]}Zqx{label[half..]}{token}Zqx";
    }

    // A postal code is at most 20 characters: start and end only.
    private static string MarkShort(string token, string label) => $"Zqx{token[..4]}{label}Zqx";

    // The user name and the address of the iPath account that the legacy rows "samename" and "samemail" clash with.
    public static string NativeUserName(string token) => $"Zqxnative{token}";

    // The rows are inserted in this order, so the ids run in it: First has the lowest id and owns every address and name that the others repeat.
    public static async Task<Fakes> UsersAsync(string token, TestAccount native, string legacyConnection, CancellationToken ct)
    {
        LegacyRow Row(string kind, string? email = null, string? userName = null) =>
            new(LegacyMySql.NextId(), email ?? $"{Mark(token, kind).ToLowerInvariant()}@example.org", userName ?? Mark(token, kind), LegacyAccounts.StrongPassword)
            {
                FirstName = Mark(token, $"first{kind}"),
                FamilyName = Mark(token, $"family{kind}"),
                City = Mark(token, $"city{kind}"),
                Institute = Mark(token, $"institute{kind}"),
                Phone = Mark(token, $"phone{kind}"),
                Street = Mark(token, $"street{kind}"),
                Zip = MarkShort(token, "zip"),
                Country = Mark(token, $"country{kind}"),
                Specialisation = Mark(token, $"specialisation{kind}"),
                Title = Mark(token, $"title{kind}"),
                Subspecialisation = Mark(token, $"subspecialisation{kind}"),
                Qualification = Mark(token, $"qualification{kind}"),
                Position = Mark(token, $"position{kind}"),
            };

        var first = Row("first");
        var fakes = new Fakes(
            token,
            first,
            Row("dupmail", email: first.Email.ToUpperInvariant()),
            Row("dupname", userName: first.UserName.ToLowerInvariant()),
            Row("bademail", email: $"zqx-not-an-address-{token}-zqx"),
            Row("samename", userName: native.UserName),
            Row("samemail", email: native.Email),
            Row("accent", userName: $"Zqx{token}müZqxller{token}Zqx"),
            Row("accentplain", userName: $"Zqx{token}muZqxller{token}Zqx"),
            Row("odddeny") with { DenyValue = Mark(token, "deny") },
            Row("ban") with { DenyAccess = true, DenyReason = Mark(token, "reason") },
            Row("suspicious") with { FamilyName = Mark(token, "?family") },
            native);
        await LegacyMySql.InsertAsync(legacyConnection, ct, [.. fakes.Rows]);
        return fakes;
    }

    // What a person reads in the user report, as lines about ids: proves the sentinel assertions are not passing on an empty report.
    public static void AssertIdLines(string text, Fakes fakes)
    {
        text.Should().Contain($"legacy id {fakes.DuplicateEmail.Id}: {LegacySkipReasons.DuplicateEmail}, clashes with legacy id {fakes.First.Id}");
        text.Should().Contain($"legacy id {fakes.DuplicateUserName.Id}: {LegacySkipReasons.DuplicateUserName}, clashes with legacy id {fakes.First.Id}");
        text.Should().Contain($"legacy id {fakes.SameUserNameAsAccount.Id}: {LegacySkipReasons.UserNameOfAnotherAccount}, clashes with an existing iPath account");
        text.Should().Contain($"legacy id {fakes.SameEmailAsAccount.Id}: {LegacySkipReasons.EmailOfAnotherAccount}, clashes with an existing iPath account");
        text.Should().Contain($"{LegacySkipReasons.InvalidEmail}: ", "the skipped row is counted by its reason");
        text.Should().Contain($"legacy ids {fakes.AccentWith.Id}, {fakes.AccentWithout.Id}");
        LineStartingWith(text, $"  {LegacyProblemKinds.UnexpectedDenyValue} in denyaccess:").Should().Contain(fakes.OddDenyValue.Id.ToString(CultureInfo.InvariantCulture));
        LineStartingWith(text, $"  {LegacyProblemKinds.SuspiciousCharacter} in FamilyName:").Should().Contain(fakes.SuspiciousName.Id.ToString(CultureInfo.InvariantCulture));
    }

    // The legacy database of a class fixture is shared by its tests, so a count or an id list can hold the rows of another test.
    private static string LineStartingWith(string text, string prefix) =>
        text.ReplaceLineEndings("\n").Split('\n').Single(l => l.StartsWith(prefix, StringComparison.Ordinal));

    // IMPORT-PRIVACY1 fix round: a failure whose exception message carries a value, as a driver's "Duplicate entry '<value>'" does. The
    // value has its own letters (xqf), so it can be asserted absent from a whole channel, even one that holds the scene's own names
    // (the audit entries of the creation events).
    public sealed record Fault(string Token, string Value, string Message)
    {
        public IReadOnlyList<string> Sentinels => [Token, "xqf", Value, Message];

        public InvalidOperationException Exception() => new(Message);

        public static Fault New()
        {
            var token = NewToken();
            var value = $"Xqf{token}fa" + $"Xqfult{token}Xqf";
            return new Fault(token, value, $"Duplicate entry '{value}' for key 'uq_synthetic'");
        }
    }

    public static void AssertNoSentinel(IEnumerable<(string Channel, string Text)> channels, IEnumerable<string> sentinels)
    {
        var all = channels.ToList();
        all.Should().NotBeEmpty();
        foreach (var (channel, text) in all)
        {
            foreach (var sentinel in sentinels.Distinct())
            {
                var at = text.IndexOf(sentinel, StringComparison.OrdinalIgnoreCase);
                at.Should().BeNegative($"'{sentinel}' must not appear in {channel}: ...{(at < 0 ? string.Empty : text.Substring(Math.Max(0, at - 80), Math.Min(200, text.Length - Math.Max(0, at - 80))))}...");
            }
        }
    }
}

// The in-process side, through the host, on both databases: the reports, the host's log, the stored run log and the audit entries.
public abstract partial class LegacyImportPrivacyTests
{
    private static readonly string[] ImportObjectTypes =
    [
        DomainEventMappings.LegacyImportObjectType,
        DomainEventMappings.LegacyStructureImportObjectType,
        DomainEventMappings.LegacyGroupImportObjectType,
    ];

    private readonly LegacyContentImportFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly LegacyContent _content;

    protected LegacyImportPrivacyTests(LegacyContentImportFixture fixture)
    {
        Assert.SkipWhen(fixture.SkipReason is not null, fixture.SkipReason ?? string.Empty);
        _fixture = fixture;
        _factory = fixture.Factory;
        _content = fixture.Content;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ImportPrivacyData.Fakes> FakeUsersAsync()
    {
        var token = ImportPrivacyData.NewToken();
        var native = await _factory.CreateAccountAsync("zqxnative", Ct, userName: ImportPrivacyData.NativeUserName(token));
        return await ImportPrivacyData.UsersAsync(token, native, _content.ConnectionString, Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UserImport_EverySkipReason_NoNameOrAddressInTheReportTheLogsOrTheAuditEntry()
    {
        var fakes = await FakeUsersAsync();
        var logsBefore = _factory.Logs.Events.Count;

        var dry = await _factory.ImportLegacyAsync(_content.ConnectionString, Ct, dryRun: true);
        var real = await _factory.ImportLegacyAsync(_content.ConnectionString, Ct);
        var again = await _factory.ImportLegacyAsync(_content.ConnectionString, Ct);

        real.Outcome.Should().Be(LegacyImportOutcome.Imported);
        var ids = fakes.Rows.Select(r => r.Id).ToHashSet();
        real.Duplicates.Where(d => ids.Contains(d.LegacyId)).Select(d => d.Reason).Should().BeEquivalentTo(
            [LegacySkipReasons.DuplicateEmail, LegacySkipReasons.DuplicateUserName, LegacySkipReasons.UserNameOfAnotherAccount, LegacySkipReasons.EmailOfAnotherAccount]);
        ImportPrivacyData.AssertIdLines(dry.ToText(), fakes);
        ImportPrivacyData.AssertIdLines(real.ToText(), fakes);
        ImportPrivacyData.AssertIdLines(again.ToText(), fakes);
        var logs = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        logs.Should().Contain(l => l.Contains("Legacy user import", StringComparison.Ordinal), "the log was captured");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking()
            .Where(e => e.ObjectType == DomainEventMappings.LegacyImportObjectType)
            .Select(e => e.ObjectId + "|" + e.Action + "|" + e.Payload)
            .ToListAsync(Ct));
        audit.Should().Contain(a => a.StartsWith(real.RunId.ToString(), StringComparison.Ordinal), "the run has its audit entry");

        ImportPrivacyData.AssertNoSentinel(
            logs.Select(l => ("a log line", l))
                .Concat(audit.Select(a => ("an audit entry", a)))
                .Concat([("the dry run report", dry.ToText()), ("the real run report", real.ToText()), ("the second run report", again.ToText())]),
            fakes.Sentinels());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StructureAndContentImport_FakeNamesTitlesAndTexts_NothingPersonalInAnyChannel()
    {
        var markers = new List<string>();
        var scene = await LegacyContentImportTests.SceneAsync(_content, 2, markers: markers);
        var fakes = await FakeUsersAsync();
        var folder = Directory.CreateTempSubdirectory("ipath-privacy-playbook-").FullName;
        var logsBefore = _factory.Logs.Events.Count;
        var progress = new List<string>();
        try
        {
            LegacyStructureReport dryStructure;
            LegacyStructureReport structure;
            await using (var scope = _factory.Services.CreateAsyncScope())
            {
                var import = scope.ServiceProvider.GetRequiredService<LegacyStructureImport>();
                dryStructure = await import.RunAsync(new LegacyStructureRequest("test-operator", [scene.Group], DryRun: true), Ct, progress.Add);
                structure = await import.RunAsync(new LegacyStructureRequest("test-operator", [scene.Group]), Ct, progress.Add);
            }

            structure.Complete.Should().BeTrue();
            var content = await LegacyContentImportTests.RunContentAsync(_factory, new LegacyContentRequest("test-operator", [scene.Group], PlaybookExamples: 3, PlaybookFolder: folder), progress: progress);
            await _content.ExecuteAsync($"UPDATE annotation SET status = {LegacyContentMapping.AnnotationDeleted} WHERE id = {scene.Comments[0]}", Ct);
            var second = await LegacyContentImportTests.RunContentAsync(_factory, new LegacyContentRequest("test-operator", [scene.Group]), progress: progress);

            content.Groups.Should().ContainSingle().Which.Outcome.Should().Be("Done");
            content.PlaybookFile.Should().NotBeNull();
            var playbook = await File.ReadAllTextAsync(Path.Combine(folder, content.PlaybookFile!), Ct);
            var runLog = await _factory.WithDbContextAsync(db => db.LegacyImportLogLines.AsNoTracking().Select(l => l.Text).ToListAsync(Ct));
            runLog.Should().NotBeEmpty("the run log is stored");
            var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking()
                .Where(e => ImportObjectTypes.Contains(e.ObjectType) || e.Action == "RunSince")
                .Select(e => e.ObjectType + "|" + e.ObjectId + "|" + e.Action + "|" + e.Payload)
                .ToListAsync(Ct));
            audit.Should().Contain(a => a.StartsWith(DomainEventMappings.LegacyStructureImportObjectType, StringComparison.Ordinal), "the structure run has its audit entry");
            var logs = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
            logs.Should().Contain(l => l.Contains("Legacy content import", StringComparison.Ordinal), "the log was captured");
            ImportPrivacyData.AssertIdLines(dryStructure.Users.ToText(), fakes);
            ImportPrivacyData.AssertIdLines(structure.Users.ToText(), fakes);

            // The imported owner's own name and address are the data the import protects, too.
            var owner = (await _factory.FindByLegacyIdAsync(scene.OwnerId, Ct))!;
            var sentinels = markers.Concat(scene.Values).Concat(fakes.Sentinels()).Concat([owner.UserName!, owner.Email!]).ToList();
            ImportPrivacyData.AssertNoSentinel(
                logs.Select(l => ("a log line", l))
                    .Concat(runLog.Select(l => ("a stored run log line", l)))
                    .Concat(audit.Select(a => ("an audit entry", a)))
                    .Concat(progress.Select(p => ("a progress line", p)))
                    .Concat(content.Groups.Select(g => ("a content line", LegacyContentReport.Line(g))))
                    .Concat(
                    [
                        ("the dry run structure report", dryStructure.ToText()),
                        ("the structure report", structure.ToText()),
                        ("the content report", content.ToText()),
                        ("the second content report", second.ToText()),
                        ("the review playbook", playbook),
                    ]),
                sentinels);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

public abstract partial class LegacyImportPrivacyTests
{
    private const string FailedByType = $"Failed:{nameof(InvalidOperationException)}";

    // Everything a person or a file could read afterwards, for the faulting runs: the log of the host (message, properties and exception
    // of every event), the stored run log, the WHOLE audit table and the error text of every job.
    private async Task<List<(string Channel, string Text)>> AfterFailureAsync(int logsBefore, IEnumerable<(string Channel, string Text)> shown)
    {
        var logs = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        var runLog = await _factory.WithDbContextAsync(db => db.LegacyImportLogLines.AsNoTracking().Select(l => l.Text).ToListAsync(Ct));
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Select(e => e.ObjectType + "|" + e.ObjectId + "|" + e.Action + "|" + e.Payload).ToListAsync(Ct));
        var jobErrors = await _factory.WithDbContextAsync(db => db.LegacyGroupImportJobs.AsNoTracking().Select(j => j.LastError ?? string.Empty).ToListAsync(Ct));
        runLog.Should().NotBeEmpty("the run log was captured");
        audit.Should().NotBeEmpty("the audit was captured");
        logs.Should().Contain(l => l.Contains(nameof(InvalidOperationException), StringComparison.Ordinal), "the failure itself is logged by its type name");
        return
        [
            .. logs.Select(l => ("a log line", l)),
            .. runLog.Select(l => ("a stored run log line", l)),
            .. audit.Select(a => ("an audit entry", a)),
            .. jobErrors.Select(e => ("a job's last error", e)),
            .. shown,
        ];
    }

    // The user import: an unexpected exception (a driver or a conversion exception names its value) reaches no log, audit entry or
    // stored line from the import itself; what the command prints for it is covered by the command test.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UserImport_ExceptionWithAValueInItsMessage_ThatValueIsInNoChannel()
    {
        var fault = ImportPrivacyData.Fault.New();
        await FakeUsersAsync();
        var logsBefore = _factory.Logs.Events.Count;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _factory.ImportLegacyAsync(_content.ConnectionString, Ct, pause: stage => stage == LegacyImportStage.InTransaction ? throw fault.Exception() : Task.CompletedTask));

        thrown.Message.Should().Be(fault.Message, "the exception is the faulting source's own");
        var logs = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Select(e => e.ObjectType + "|" + e.ObjectId + "|" + e.Action + "|" + e.Payload).ToListAsync(Ct));
        var runLog = await _factory.WithDbContextAsync(db => db.LegacyImportLogLines.AsNoTracking().Select(l => l.Text).ToListAsync(Ct));
        logs.Should().Contain(l => l.Contains("Legacy user import", StringComparison.Ordinal), "the log was captured");
        ImportPrivacyData.AssertNoSentinel(
            logs.Select(l => ("a log line", l)).Concat(audit.Select(a => ("an audit entry", a))).Concat(runLog.Select(l => ("a stored run log line", l))),
            fault.Sentinels);
    }

    // The structure import: a group whose run fails is reported by the exception's type name; the message stays out of the report, the
    // progress lines, the log, the run log and the audit.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StructureImport_GroupRunFailsWithAValueInTheMessage_ReportedByTypeNameOnly()
    {
        var fault = ImportPrivacyData.Fault.New();
        var scene = await LegacyContentImportTests.SceneAsync(_content, 2, markers: []);
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        hooks.AfterBatch = (_, _) => throw fault.Exception();
        var logsBefore = _factory.Logs.Events.Count;
        var progress = new List<string>();
        LegacyStructureReport report;
        try
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            report = await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>().RunAsync(new LegacyStructureRequest("test-operator", [scene.Group]), Ct, progress.Add);
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        report.GroupsSkipped.Should().Equal(new LegacyStructureGroupSkip(scene.Group, FailedByType));
        report.Complete.Should().BeFalse();
        var channels = await AfterFailureAsync(logsBefore, progress.Select(p => ("a progress line", p)).Append(("the structure report", report.ToText())));
        report.ToText().Should().Contain(FailedByType);
        ImportPrivacyData.AssertNoSentinel(channels, fault.Sentinels);
    }

    // The content import: the same, for the group's outcome ("Failed:<type>"), the report, the progress lines and the log.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ContentImport_GroupRunFailsWithAValueInTheMessage_ReportedByTypeNameOnly()
    {
        var fault = ImportPrivacyData.Fault.New();
        var scene = await LegacyContentImportTests.SceneAsync(_content, 3, markers: []);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>().RunAsync(new LegacyStructureRequest("test-operator", [scene.Group]), Ct)).Complete.Should().BeTrue();
        }

        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        hooks.AfterBatch = (phase, _) => phase == LegacyImportPhase.Cases ? throw fault.Exception() : Task.CompletedTask;
        var logsBefore = _factory.Logs.Events.Count;
        var progress = new List<string>();
        LegacyContentReport report;
        try
        {
            report = await LegacyContentImportTests.RunContentAsync(_factory, new LegacyContentRequest("test-operator", [scene.Group]), progress: progress);
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        var group = report.Groups.Should().ContainSingle().Subject;
        group.Outcome.Should().Be(FailedByType);
        report.ExitCode.Should().Be(2);
        var channels = await AfterFailureAsync(
            logsBefore,
            progress.Select(p => ("a progress line", p)).Append(("the content report", report.ToText())).Append(("the content line", LegacyContentReport.Line(group))));
        report.ToText().Should().Contain(FailedByType);
        ImportPrivacyData.AssertNoSentinel(channels, fault.Sentinels);
    }
}

public sealed class SqliteLegacyImportPrivacyTests(SqliteLegacyContentImportFixture fixture)
    : LegacyImportPrivacyTests(fixture), IClassFixture<SqliteLegacyContentImportFixture>;

public sealed class PostgresLegacyImportPrivacyTests(PostgresLegacyContentImportFixture fixture)
    : LegacyImportPrivacyTests(fixture), IClassFixture<PostgresLegacyContentImportFixture>;

// The command side, as an operator runs it: the host as a process on a Sqlite file (the console output and the --report file are
// the host's own), against the legacy MySQL container of the tests. The database behind is not what these lines depend on, so
// one provider is enough here; the in-process tests above run on both.
public sealed class LegacyImportCommandPrivacyTests(LegacyMySql legacy) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ipath-privacy-cmd-").FullName;
    private static readonly string[] ImportObjectTypes =
    [
        DomainEventMappings.LegacyImportObjectType,
        DomainEventMappings.LegacyStructureImportObjectType,
        DomainEventMappings.LegacyGroupImportObjectType,
    ];

    private string? _legacyConnection;
    private int _group;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Database => Path.Combine(_folder, "target.db");

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString();

    public async ValueTask InitializeAsync()
    {
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        await db.Database.MigrateAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact(Timeout = 600_000)]
    public async Task Commands_FakeRows_ConsoleReportFilesStoredLogsAndAuditEntriesHoldNothingPersonal()
    {
        var markers = new List<string>();
        var content = await LegacyContent.CreateAsync(legacy, Ct);
        _legacyConnection = content.ConnectionString;
        var scene = await LegacyContentImportTests.SceneAsync(content, 2, markers: markers);
        _group = scene.Group;
        var token = ImportPrivacyData.NewToken();
        var native = await AddNativeAccountAsync(token);
        var fakes = await ImportPrivacyData.UsersAsync(token, native, content.ConnectionString, Ct);
        var outputs = new List<(string Channel, string Text)>();

        var dry = await RunAsync(outputs, "dry-run-users", "import-legacy-users", "--dry-run", "--report", Report("users-dry"));
        var users = await RunAsync(outputs, "users", "import-legacy-users", "--target", "target.db", "--report", Report("users"));
        var structure = await RunAsync(outputs, "structure", "import-legacy-structure", "--target", "target.db", "--report", Report("structure"));
        var contents = await RunAsync(outputs, "content", "import-legacy-content", "--target", "target.db", "--group", scene.Group.ToString(CultureInfo.InvariantCulture), "--report", Report("content"));

        new[] { dry, users, structure, contents }.Should().OnlyContain(r => r == 0, string.Join("\n---\n", outputs.Select(o => o.Text)));
        ImportPrivacyData.AssertIdLines(outputs.Single(o => o.Channel == "console of dry-run-users").Text, fakes);
        ImportPrivacyData.AssertIdLines(File.ReadAllText(Report("users-dry")), fakes);
        ImportPrivacyData.AssertIdLines(File.ReadAllText(Report("users")), fakes);
        outputs.Single(o => o.Channel == "console of content").Text.Should().Contain($"legacy group {scene.Group}: Done");

        var (runLog, audit) = await StoredAsync();
        runLog.Should().NotBeEmpty("the run log is stored");
        audit.Should().Contain(a => a.StartsWith(DomainEventMappings.LegacyStructureImportObjectType, StringComparison.Ordinal));
        var owner = await OwnerAsync(scene.OwnerId);
        var channels = outputs
            .Concat(new[] { "users-dry", "users", "structure", "content" }.Select(n => ($"the report file of {n}", File.ReadAllText(Report(n)))))
            .Concat(runLog.Select(l => ("a stored run log line", l)))
            .Concat(audit.Select(a => ("an audit entry", a)))
            .Concat(Directory.EnumerateFiles(_folder, "review-playbook-*.md").Select(f => ($"the review playbook", File.ReadAllText(f))));
        ImportPrivacyData.AssertNoSentinel(channels, markers.Concat(scene.Values).Concat(fakes.Sentinels()).Concat(owner));
    }

    // IMPORT-PRIVACY1 fix round: an unexpected exception whose MESSAGE carries a value. The legacy connection names a database that
    // does not exist; the MySQL driver answers "Unknown database '<name>'", with the name in the message (as a driver's duplicate-key or
    // conversion message names its value). Each command prints the exception type and a fixed text, exits non-zero, and the value is
    // on no console, in no report file, no stored run log line and no audit entry.
    [Fact(Timeout = 600_000)]
    public async Task Commands_UnexpectedExceptionWithAValueInItsMessage_PrintTheTypeNameAndNoMessage()
    {
        var content = await LegacyContent.CreateAsync(legacy, Ct);
        var scene = await LegacyContentImportTests.SceneAsync(content, 1, markers: []);
        _group = scene.Group;
        var fault = ImportPrivacyData.Fault.New();
        _legacyConnection = new MySqlConnectionStringBuilder(content.ConnectionString) { Database = fault.Value.ToLowerInvariant() }.ConnectionString;
        var outputs = new List<(string Channel, string Text)>();

        var codes = new[]
        {
            await RunAsync(outputs, "dry-run-users", "import-legacy-users", "--dry-run", "--report", Report("users-dry")),
            await RunAsync(outputs, "users", "import-legacy-users", "--target", "target.db", "--report", Report("users")),
            await RunAsync(outputs, "structure", "import-legacy-structure", "--target", "target.db", "--report", Report("structure")),
            await RunAsync(outputs, "content", "import-legacy-content", "--target", "target.db", "--group", scene.Group.ToString(CultureInfo.InvariantCulture), "--report", Report("content")),
        };

        codes.Should().OnlyContain(c => c != 0, "a failed import ends with a failure exit code");
        var shown = string.Join("\n---\n", outputs.Select(o => $"{o.Channel}: {o.Text}"));
        foreach (var name in new[] { "dry-run-users", "users", "structure" })
        {
            outputs.Single(o => o.Channel == $"console of {name}").Text.Should().Contain(nameof(MySqlException), $"the type name is the diagnosis of the {name} step ({shown})");
        }

        var (runLog, audit) = await StoredAsync();
        var files = new[] { "users-dry", "users", "structure", "content" }.Where(n => File.Exists(Report(n))).Select(n => ($"the report file of {n}", File.ReadAllText(Report(n))));
        ImportPrivacyData.AssertNoSentinel(
            outputs.Concat(files).Concat(runLog.Select(l => ("a stored run log line", l))).Concat(audit.Select(a => ("an audit entry", a))),
            fault.Sentinels.Append(fault.Value.ToLowerInvariant()));
    }

    // An account registered in iPath itself (not imported): the legacy rows that repeat its user name or address are skipped.
    private async Task<TestAccount> AddNativeAccountAsync(string token)
    {
        var account = new TestAccount(Guid.NewGuid(), $"zqxnative{token}@example.org", ImportPrivacyData.NativeUserName(token), null);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var user = User.Register(account.Id, account.UserName, account.Email, RegistrationMethods.EmailAndPassword, true, DateTimeOffset.UtcNow);
        user.NormalizedUserName = account.UserName.ToUpperInvariant();
        user.NormalizedEmail = account.Email.ToUpperInvariant();
        user.SecurityStamp = Guid.NewGuid().ToString();
        db.Users.Add(user);
        await db.SaveChangesAsync(Ct);
        return account;
    }

    private string Report(string name) => Path.Combine(_folder, $"{name}.txt");

    private async Task<(List<string> RunLog, List<string> Audit)> StoredAsync()
    {
        SqliteConnection.ClearAllPools();
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var runLog = await db.LegacyImportLogLines.AsNoTracking().Select(l => l.Text).ToListAsync(Ct);
        var audit = await db.AuditLog.AsNoTracking()
            .Where(e => ImportObjectTypes.Contains(e.ObjectType))
            .Select(e => e.ObjectType + "|" + e.ObjectId + "|" + e.Action + "|" + e.Payload)
            .ToListAsync(Ct);
        return (runLog, audit);
    }

    // The imported owner's own user name and address: stored legitimately, never shown.
    private async Task<string[]> OwnerAsync(int legacyId)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var key = legacyId.ToString(CultureInfo.InvariantCulture);
        var user = await db.Users.AsNoTracking()
            .Where(u => db.UserLogins.Any(l => l.UserId == u.Id && l.ProviderKey == key))
            .Select(u => new { u.UserName, u.Email })
            .SingleAsync(Ct);
        return [user.UserName!, user.Email!];
    }

    private async Task<int> RunAsync(List<(string Channel, string Text)> outputs, string name, params string[] args)
    {
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var hostOutput = Path.Combine(RepositoryPaths.Root, "src", "iPath.Api", "bin", testOutput.Parent!.Name, testOutput.Name);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = hostOutput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(hostOutput, "iPath.Api.dll"));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["Database__Provider"] = "Sqlite";
        start.Environment["ConnectionStrings__Sqlite"] = ConnectionString;
        start.Environment[$"ConnectionStrings__{LegacyImportSettings.ConnectionStringName}"] = _legacyConnection!;
        start.Environment["App__PublicBaseUrl"] = ApiFactory.PublicBaseUrl;
        start.Environment["Mail__SenderAddress"] = ApiFactory.SenderAddress;
        start.Environment["Files__Root"] = Path.Combine(_folder, "files");
        start.Environment["LegacyImport__DefaultCommunityName"] = "Privacy default";
        start.Environment["LegacyImport__Structure__Groups__0"] = _group.ToString(CultureInfo.InvariantCulture);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        outputs.Add(($"console of {name}", await stdout + await stderr));
        return process.ExitCode;
    }
}
