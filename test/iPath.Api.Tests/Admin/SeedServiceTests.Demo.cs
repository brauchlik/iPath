using System.Net;
using System.Net.Http.Json;
using iPath.Api.Cases;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using iPath.Domain.Communities;
using iPath.Infrastructure.Development;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// seed-demo's service. The rule table is the DEMO1 report (project archive); every refusal test checks that nothing was written.
public sealed partial class SeedServiceTests
{
    private static readonly DemoSeedRequest Enabled = new(true, false, null);


    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_EmptyDatabase_CreatesTheExpectedRowsWithMarkerIdsOneBlobPerImageAndOnlyTheUserRole()
    {
        var report = await DemoSeedAsync();

        report.Succeeded.Should().BeTrue(report.Failure);
        var counts = await DemoCountsAsync();
        counts.Users.Should().Be(3);
        counts.Communities.Should().Be(1);
        counts.Groups.Should().Be(3);
        counts.Cases.Should().Be(DemoContent.Cases.Length);
        counts.Images.Should().BeGreaterThan(0).And.Be(counts.Documents);
        counts.Comments.Should().BeGreaterThan(0);
        counts.Notifications.Should().Be(0);
        counts.Mails.Should().Be(0);
        var users = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().ToListAsync(Ct));
        users.Select(u => u.Id).Should().BeEquivalentTo(DemoContent.Users.Select(u => DemoIds.Of($"user/{u.UserName}")));
        users.Should().OnlyContain(u => u.Email!.EndsWith("@demo.example") && u.ImportedOn == null && u.EmailConfirmed);
        var cases = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().ToListAsync(Ct));
        cases.Select(c => c.Id).Should().BeEquivalentTo(Enumerable.Range(1, cases.Count).Select(n => DemoIds.Of($"case/{n}")));
        (await _factory.WithDbContextAsync(db => db.Communities.SingleAsync(Ct))).Id.Should().Be(DemoIds.Of("community"));
        (await _factory.WithDbContextAsync(db => db.SystemSettings.CountAsync(s => s.DefaultCommunityId != null, Ct))).Should().Be(0);
        BlobFiles().Should().HaveCount(counts.Images, "one blob file per image");

        // The demo accounts hold only the User role; the demo admin is no system or community admin and only moderates the demo groups.
        await _factory.WithDbContextAsync(async db =>
        {
            var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id select new { ur.UserId, r.Name }).ToListAsync(Ct);
            roles.Should().HaveCount(3).And.OnlyContain(r => r.Name == Roles.User);
            (await db.CommunityMemberships.CountAsync(m => m.Role == CommunityRole.Admin, Ct)).Should().Be(0);
            var admin = DemoIds.Of("user/" + DemoContent.AdminUserName);
            var moderated = await db.GroupMembers.Where(m => m.UserId == admin && m.Role == GroupRole.Moderator).Select(m => m.GroupId).ToListAsync(Ct);
            moderated.Should().BeEquivalentTo(await db.Groups.Select(g => g.Id).ToListAsync(Ct));
            (await db.GroupMembers.CountAsync(m => m.UserId != admin && m.Role != GroupRole.Member, Ct)).Should().Be(0);
            return 0;
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Twice_SecondRunChangesNothingAndPrintsNoPassword()
    {
        await DemoSeedAsync();
        var before = await DemoCountsAsync();
        var stamps = await StampsAsync();

        var second = await DemoSeedAsync();

        second.Succeeded.Should().BeTrue(second.Failure);
        second.Created.Should().BeEmpty();
        second.Credentials.Should().BeEmpty();
        (await DemoCountsAsync()).Should().Be(before);
        (await StampsAsync()).Should().BeEquivalentTo(stamps);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_NotEnabled_RefusesAndWritesNothing()
    {
        var report = await DemoSeedAsync(Enabled with { Enabled = false });

        report.Failure.Should().Contain("Demo:Enabled");
        (await DemoCountsAsync()).Should().Be(DemoCounts.Empty);
    }

    // Break: the flag on and a real person present is exactly the case the guard exists for.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_NonDemoAccountWithoutForce_RefusesAndWritesNothing()
    {
        var real = await _factory.CreateAccountAsync("real", Ct);

        var report = await DemoSeedAsync();

        report.Failure.Should().Contain("not demo accounts").And.Contain("--force-demo");
        (await DemoCountsAsync()).Should().Be(DemoCounts.Empty with { Users = 1 });
        (await _factory.FindUserAsync(real.Id, Ct)).Email.Should().Be(real.Email);
        BlobFiles().Should().BeEmpty("a refusal writes no blob either");
    }

    // Break: --force-demo opens the door to the operator's own account, never to a legacy-imported one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_LegacyImportedAccount_RefusesEvenWithForceAndWritesNothing()
    {
        await _factory.SaveAsync(
            db => db.Users.Add(User.Import(Guid.CreateVersion7(), "legacy", "legacy@example.test", true, AccountStatus.Active, null, "wrapped", _factory.Time.GetUtcNow())),
            Ct);

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain("legacy-imported");
        (await DemoCountsAsync()).Should().Be(DemoCounts.Empty with { Users = 1 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ImportedCommunityOnly_RefusesEvenWithForce()
    {
        var now = _factory.Time.GetUtcNow();
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues("Imported", "x", "imported", null, false), now).Value;
        community.Reimport("Imported two", now);
        await _factory.SaveAsync(db => db.Communities.Add(community), Ct);

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain("legacy-imported");
        (await DemoCountsAsync()).Should().Be(DemoCounts.Empty with { Communities = 1 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ForceWithOperatorAccount_SeedsAndLeavesTheOperatorRowsUntouched()
    {
        var operatorAccount = await _factory.CreateAccountAsync("operator", Ct, roles: Roles.Admin);
        var other = await _factory.CreateCommunityAsync(Ct, "Operator");
        var before = await StampsAsync();

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Succeeded.Should().BeTrue(report.Failure);
        (await DemoCountsAsync()).Cases.Should().Be(DemoContent.Cases.Length);
        var after = await StampsAsync();
        foreach (var (key, stamp) in before.Where(s => s.Key != "audit"))
        {
            after[key].Should().Be(stamp, key);
        }

        (await _factory.FindUserAsync(operatorAccount.Id, Ct)).Email.Should().Be(operatorAccount.Email);
        (await _factory.FindCommunityAsync(other.Id, Ct)).Name.Should().Be(other.Name);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SlugTakenByAnotherCommunity_RefusesAndWritesNothing()
    {
        var squatter = Community.Create(Guid.CreateVersion7(), new CommunityValues("Squatter", "x", DemoContent.CommunitySlug, null, false), _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(db => db.Communities.Add(squatter), Ct);

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain("slug");
        (await DemoCountsAsync()).Should().Be(DemoCounts.Empty with { Communities = 1 });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_DemoNameOrAddressTakenByAnotherAccount_RefusesAndWritesNothing(bool byName)
    {
        await AddAccountAsync(
            byName ? DemoContent.ViewerUserName : TestAccounts.NewUserName("squat"),
            byName ? Mailpit.Recipient("squat") : DemoContent.EmailOf(DemoContent.ViewerUserName));

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain($"An account that is not the demo account has the name or address of {DemoContent.ViewerUserName}");
        (await DemoCountsAsync()).Should().Be(DemoCounts.Empty with { Users = 1 });
    }

    // The guard runs before the "exists already" short-cut: an import that ran after the first seed is refused, not skipped.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ImportedAccountAfterTheFirstSeed_SecondRunRefuses()
    {
        (await DemoSeedAsync()).Succeeded.Should().BeTrue();
        await _factory.SaveAsync(
            db => db.Users.Add(User.Import(Guid.CreateVersion7(), "later", "later@example.test", true, AccountStatus.Active, null, "wrapped", _factory.Time.GetUtcNow())),
            Ct);

        var second = await DemoSeedAsync(Enabled with { ForceDemo = true });

        second.Failure.Should().Contain("legacy-imported");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("group")]
    [InlineData("case")]
    [InlineData("comment")]
    public async Task Run_ImportedGroupCaseOrCommentAlone_RefusesEvenWithForceAndWritesNothing(string kind)
    {
        var now = _factory.Time.GetUtcNow();
        var owner = await _factory.CreateAccountAsync("owner", Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "Elsewhere");
        var group = kind == "group"
            ? Group.Import(Guid.CreateVersion7(), community.Id, "Imported group", 7, now).Value
            : Group.Create(Guid.CreateVersion7(), community.Id, "Native group", GroupMembershipMode.Own, null, now).Value;
        var values = new CaseValues("Title", "X-1", "Text", DescriptionFormat.Plain, null, null);
        var @case = kind == "case"
            ? Case.Import(Guid.CreateVersion7(), group.Id, owner.Id, values, LegacyCaseFields.None, CaseState.Published, now, 8, now).Value
            : Case.Create(Guid.CreateVersion7(), group.Id, owner.Id, values, now, null, now).Value;
        var comment = kind == "comment"
            ? Comment.Import(Guid.CreateVersion7(), @case.Id, null, owner.Id, "Imported comment", now, null, null, 9, now).Value
            : null;
        await _factory.SaveAsync(
            db =>
            {
                db.Groups.Add(group);
                if (kind != "group")
                {
                    db.Cases.Add(@case);
                }

                if (comment is not null)
                {
                    db.Comments.Add(comment);
                }
            },
            Ct);

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain("legacy-imported");
        (await DemoCountsAsync()).Communities.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ImportRunRecorded_RefusesEvenWithForce()
    {
        var operatorAccount = await _factory.CreateAccountAsync("operator", Ct);
        await _factory.SaveAsync(db => db.LegacyImportRuns.Add(LegacyImportRun.Start(Guid.CreateVersion7(), 1, operatorAccount.Id, _factory.Time.GetUtcNow())), Ct);

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain("legacy-imported");
        (await DemoCountsAsync()).Communities.Should().Be(0);
    }

    // --force-demo allows the operator account, not other people content and not a real front page.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ForceWithACaseOfANonDemoAccount_RefusesAndWritesNothing()
    {
        var operatorAccount = await _factory.CreateAccountAsync("operator", Ct);
        var now = _factory.Time.GetUtcNow();
        var community = await _factory.CreateCommunityAsync(Ct, "Elsewhere");
        var group = Group.Create(Guid.CreateVersion7(), community.Id, "Native group", GroupMembershipMode.Own, null, now).Value;
        var @case = Case.Create(Guid.CreateVersion7(), group.Id, operatorAccount.Id, new CaseValues("Title", "X-1", "Text", DescriptionFormat.Plain, null, null), now, null, now).Value;
        await _factory.SaveAsync(
            db =>
            {
                db.Groups.Add(group);
                db.Cases.Add(@case);
            },
            Ct);

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain("real content");
        (await DemoCountsAsync()).Communities.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ForceWithARealDefaultCommunity_RefusesAndWritesNothing()
    {
        await _factory.CreateAccountAsync("operator", Ct);
        var front = await _factory.CreateCommunityAsync(Ct, "Front page");
        await _factory.SetDefaultCommunityAsync(front.Id, Ct);

        var report = await DemoSeedAsync(Enabled with { ForceDemo = true });

        report.Failure.Should().Contain("default community");
        (await DemoCountsAsync()).Communities.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_WeakSuppliedPassword_RefusesAndWritesNothing()
    {
        var report = await DemoSeedAsync(Enabled with { Password = "short" });

        report.Failure.Should().Contain("Demo:Password");
        (await DemoCountsAsync()).Should().Be(DemoCounts.Empty);
    }

    // A failed save removes the blobs it wrote.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_FinalSaveFailed_NoAccountContentOrBlobFileLeft()
    {
        _factory.Faults.Arm(DemoContent.CommunityName, Fault.CollidingInsert);

        var failed = await DemoSeedAsync();

        failed.Succeeded.Should().BeFalse();
        var counts = await DemoCountsAsync();
        counts.Users.Should().Be(0);
        counts.Cases.Should().Be(0);
        counts.Groups.Should().Be(0);
        BlobFiles().Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_GeneratedPasswords_AreDistinctSignInWorkAndNeverReachTheLogs()
    {
        var report = await DemoSeedAsync();

        report.Credentials.Select(c => c.UserName).Should().BeEquivalentTo(DemoContent.ViewerUserName, DemoContent.AuthorUserName);
        report.Credentials.Select(c => c.Password).Append(report.AdminPassword!.Value).Distinct().Should().HaveCount(3);
        foreach (var (userName, password) in report.Credentials.Append((DemoContent.AdminUserName, report.AdminPassword!.Value)))
        {
            await _factory.SignInAsync(new TestAccount(Guid.Empty, DemoContent.EmailOf(userName), userName, password), Ct);
            _factory.Logs.Events.Select(LogCapture.FullText).Should().NotContain(t => t.Contains(password, StringComparison.Ordinal));
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SuppliedPassword_IsUsedForViewerAndAuthorAndNotReturned()
    {
        var report = await DemoSeedAsync(Enabled with { Password = TestAccounts.Password });

        report.Credentials.Should().BeEmpty();
        foreach (var spec in DemoContent.Users.Where(u => u.UserName != DemoContent.AdminUserName))
        {
            await _factory.SignInAsync(new TestAccount(Guid.Empty, DemoContent.EmailOf(spec.UserName), spec.UserName, TestAccounts.Password), Ct);
        }
    }

    // The access matrix still holds for the seeded content: the viewer sees the open group and the club, not the panel
    // and not the author's draft; the author sees the draft; a stranger sees nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Seeded_ContentIsVisibleToTheRightMembersOnly()
    {
        var report = await DemoSeedAsync();
        async Task<HttpClient> SignIn(string userName) =>
            await _factory.SignInAsync(
                new TestAccount(Guid.Empty, DemoContent.EmailOf(userName), userName, report.Credentials.Single(c => c.UserName == userName).Password),
                Ct);

        var viewer = await SignIn(DemoContent.ViewerUserName);
        var author = await SignIn(DemoContent.AuthorUserName);
        var admin = await _factory.SignInAsync(new TestAccount(Guid.Empty, DemoContent.EmailOf(DemoContent.AdminUserName), DemoContent.AdminUserName, report.AdminPassword!.Value), Ct);
        var stranger = (await _factory.SignedInClientAsync("stranger", Ct)).Client;

        (await GroupNamesAsync(viewer)).Should().BeEquivalentTo(DemoContent.OpenGroupName, DemoContent.ClubGroupName);
        (await GroupNamesAsync(author)).Should().BeEquivalentTo(DemoContent.OpenGroupName, DemoContent.PanelGroupName, DemoContent.ClubGroupName);
        (await GroupNamesAsync(admin)).Should().HaveCount(3);
        (await GroupNamesAsync(stranger)).Should().BeEmpty();

        var viewerIds = await VisibleCaseIdsAsync(viewer);
        var authorIds = await VisibleCaseIdsAsync(author);
        var panelCase = DemoIds.Of("case/6");
        var draft = DemoIds.Of("case/5");
        viewerIds.Should().NotContain([panelCase, draft]).And.Contain([DemoIds.Of("case/1"), DemoIds.Of("case/8")]);
        authorIds.Should().Contain(panelCase);
        (await author.GetAsync($"/api/cases/{draft}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.GetAsync($"/api/cases/{panelCase}", Ct)).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await viewer.GetAsync($"/api/cases/{draft}", Ct)).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await stranger.GetAsync($"/api/cases/{DemoIds.Of("case/1")}", Ct)).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await viewer.GetAsync($"/api/cases/{DemoIds.Of("case/1")}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<string[]> GroupNamesAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!.Select(g => g.Name)];

    private async Task<HashSet<Guid>> VisibleCaseIdsAsync(HttpClient client)
    {
        var ids = new HashSet<Guid>();
        foreach (var group in (await client.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!)
        {
            var page = (await client.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group.Id}/cases?pageSize=100", JsonOptions, Ct))!;
            ids.UnionWith(page.Items.Select(c => c.Id));
        }

        return ids;
    }

    private sealed record DemoCounts(int Users, int Communities, int Groups, int Cases, int Documents, int Images, int Comments, int Notifications, int Mails)
    {
        public static DemoCounts Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0);
    }

    private Task<DemoCounts> DemoCountsAsync() =>
        _factory.WithDbContextAsync(async db => new DemoCounts(
            await db.Users.CountAsync(Ct),
            await db.Communities.CountAsync(Ct),
            await db.Groups.CountAsync(Ct),
            await db.Cases.CountAsync(Ct),
            await db.CaseDocuments.CountAsync(Ct),
            await db.CaseImages.CountAsync(Ct),
            await db.Comments.CountAsync(Ct),
            await db.Notifications.CountAsync(Ct),
            await db.MailMessages.CountAsync(Ct)));

    // One string per user and community: what a change to the row would alter. The audit log is counted in, so a run
    // that wrote nothing leaves it as it was.
    private Task<Dictionary<string, string>> StampsAsync() =>
        _factory.WithDbContextAsync(async db =>
        {
            var result = new Dictionary<string, string>();
            foreach (var u in await db.Users.AsNoTracking().ToListAsync(Ct))
            {
                result[$"user/{u.Id}"] = $"{u.Email}|{u.PasswordHash}|{u.SecurityStamp}|{u.ConcurrencyStamp}|{u.AccessFailedCount}";
            }

            foreach (var c in await db.Communities.AsNoTracking().ToListAsync(Ct))
            {
                result[$"community/{c.Id}"] = $"{c.Name}|{c.Slug}|{c.ModifiedOn:O}";
            }

            foreach (var c in await db.Cases.AsNoTracking().ToListAsync(Ct))
            {
                result[$"case/{c.Id}"] = $"{c.Title}|{c.State}|{c.ModifiedOn:O}|{c.Version}";
            }

            foreach (var g in await db.Groups.AsNoTracking().ToListAsync(Ct))
            {
                result[$"group/{g.Id}"] = $"{g.Name}|{g.ModifiedOn:O}";
            }

            foreach (var c in await db.Comments.AsNoTracking().ToListAsync(Ct))
            {
                result[$"comment/{c.Id}"] = $"{c.Text}|{c.ModifiedOn:O}";
            }

            result["audit"] = (await db.AuditLog.CountAsync(Ct)).ToString();
            return result;
        });

    private IEnumerable<string> BlobFiles() => Directory.Exists(_factory.FilesRoot)
        ? Directory.GetFiles(_factory.FilesRoot, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal))
        : [];

    private async Task AddAccountAsync(string userName, string email)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var user = User.Register(Guid.CreateVersion7(), userName, email, RegistrationMethods.EmailAndPassword, true, _factory.Time.GetUtcNow());
        (await users.CreateAsync(user, TestAccounts.Password)).Succeeded.Should().BeTrue();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
    }

    private async Task<DemoSeedReport> DemoSeedAsync(DemoSeedRequest? request = null)
    {
        _factory.SkipIfUnavailable();
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DemoSeed>().RunAsync(request ?? Enabled, Ct);
    }
}
