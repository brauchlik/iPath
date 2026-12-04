using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace iPath.Api.Tests.LegacyImport;

// The legacy user import from a MySQL 5.7 container holding synthetic rows stored like the real ones (double-encoded).
public abstract class LegacyImportTests(ApiFactory factory, LegacyMySql legacy)
{
    private readonly ApiFactory _factory = Initialize(factory, legacy);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_DoubleEncodedNames_DecodedLikeTheLegacyRows()
    {
        var row = LegacyAccounts.Row("umlaut") with
        {
            UserName = $"Müller-Ša{LegacyMySql.NextId()}",
            FirstName = "Jürgen",
            FamilyName = "Müller-Lüdenscheidt",
            City = "Zürich",
        };
        var cyrillic = LegacyAccounts.Row("cyrillic") with
        {
            UserName = $"Александр ė {LegacyMySql.NextId()}",
            FirstName = "Александр",
            FamilyName = "Šimkūnė",
        };
        var connection = await legacy.CreateDatabaseAsync(Ct, row, cyrillic);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Problems.Should().NotContain(p => p.Kind == LegacyProblemKinds.NotDoubleEncoded || p.Kind == LegacyProblemKinds.DecodingDiffers);
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user!.UserName.Should().Be(row.UserName);
        (await ProfileAsync(user.Id)).Should().BeEquivalentTo(new { FirstName = "Jürgen", FamilyName = "Müller-Lüdenscheidt", City = "Zürich" });
        var other = await _factory.FindByLegacyIdAsync(cyrillic.Id, Ct);
        other!.UserName.Should().Be(cyrillic.UserName);
        (await ProfileAsync(other.Id)).Should().BeEquivalentTo(new { FirstName = "Александр", FamilyName = "Šimkūnė" });
    }

    // The rows are stored exactly as the PHP iPath stored them: the column holds the latin1 reading of the UTF-8 bytes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SyntheticRows_StoredDoubleEncoded_ColumnHoldsTheLatin1ReadingOfTheUtf8Bytes()
    {
        var row = LegacyAccounts.Row("shape") with { UserName = $"Müller{LegacyMySql.NextId()}" };
        var connection = await legacy.CreateDatabaseAsync(Ct, row);

        var people = await LegacyUserSource.ReadAsync(connection, Ct);

        var stored = people.Single().UserName.Stored;
        stored.Should().StartWith("MÃ¼ller", "'ü' is C3 BC in UTF-8, read as latin1 'Ã' and '¼'");
        people.Single().UserName.Decoded.Should().Be(row.UserName);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_RowNotDoubleEncoded_ImportedAsStoredAndReported()
    {
        var row = LegacyAccounts.Row("plain") with { FamilyName = "Ελληνικά", StoredWithoutDoubleEncoding = true };
        var connection = await legacy.CreateDatabaseAsync(Ct, row);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Problems.Should().ContainEquivalentOf(new LegacyProblem(row.Id, "data", LegacyProblemKinds.NotDoubleEncoded));
        (await ProfileAsync((await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id)).FamilyName.Should().Be("Ελληνικά");
    }

    // The maintainer's rule: the oldest row (lowest legacy id) gets the address or name; the others are skipped and listed, in
    // any spelling of the clash.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("email", false)]
    [InlineData("email", true)]
    [InlineData("username", false)]
    [InlineData("username", true)]
    public async Task Import_DuplicateEmailOrUserName_OldestImportedOthersSkippedAndListed(string field, bool otherSpelling)
    {
        var first = LegacyAccounts.Row("first");
        var spelled = (string value) => otherSpelling ? $" {value.ToUpperInvariant()} " : value;
        var second = field == "email"
            ? LegacyAccounts.Row("second") with { Id = first.Id + 1_000_000, Email = spelled(first.Email) }
            : LegacyAccounts.Row("second") with { Id = first.Id + 1_000_000, UserName = spelled(first.UserName) };
        var connection = await legacy.CreateDatabaseAsync(Ct, second, first);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        var reason = field == "email" ? LegacySkipReasons.DuplicateEmail : LegacySkipReasons.DuplicateUserName;
        report.Duplicates.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            LegacyId = second.Id,
            Reason = reason,
            ClashesWith = (int?)first.Id,
            Status = (int?)0,
        });
        report.Imported.Should().Be(1);
        report.Skipped.Should().Contain(reason, 1);
        (await _factory.FindByLegacyIdAsync(first.Id, Ct)).Should().NotBeNull();
        (await _factory.FindByLegacyIdAsync(second.Id, Ct)).Should().BeNull();
        report.ToText().Should().Contain($"legacy id {second.Id}: {reason}, clashes with legacy id {first.Id}");
    }

    // A chain: A and B share an email, B and C a user name. B is skipped and claims nothing, so C keeps its name.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ChainOfClashes_SkippedRowClaimsNothing()
    {
        var a = LegacyAccounts.Row("chain-a");
        var b = LegacyAccounts.Row("chain-b") with { Email = a.Email };
        var c = LegacyAccounts.Row("chain-c") with { UserName = b.UserName };
        var connection = await legacy.CreateDatabaseAsync(Ct, c, b, a);

        var report = await _factory.ImportLegacyAsync(connection, Ct);
        var again = await _factory.ImportLegacyAsync(connection, Ct);

        report.Duplicates.Select(d => d.LegacyId).Should().Equal(b.Id);
        again.Duplicates.Should().BeEquivalentTo(report.Duplicates, "a re-run makes the same choice");
        (await _factory.FindByLegacyIdAsync(a.Id, Ct)).Should().NotBeNull();
        (await _factory.FindByLegacyIdAsync(c.Id, Ct))!.UserName.Should().Be(b.UserName);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_AddressOfAnAccountRegisteredInIPath_LegacyRowSkipped()
    {
        var account = await _factory.CreateAccountAsync("native", Ct);
        var row = LegacyAccounts.Row("native") with { Email = account.Email.ToUpperInvariant() };
        var connection = await legacy.CreateDatabaseAsync(Ct, row);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Duplicates.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            LegacyId = row.Id,
            Reason = LegacySkipReasons.EmailOfAnotherAccount,
            ClashesWith = (int?)null,
        });
        (await _factory.FindUserAsync(account.Id, Ct)).ImportedOn.Should().BeNull("the existing account is not touched");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_DryRun_ReportsWhatItWouldDoAndWritesNoAccount()
    {
        var existing = LegacyAccounts.Row("dryexisting");
        await _factory.ImportAsync(legacy, Ct, existing);
        var existingId = (await _factory.FindByLegacyIdAsync(existing.Id, Ct))!.Id;
        var rows = new[] { existing with { FirstName = "Changed" }, LegacyAccounts.Row("dry1"), LegacyAccounts.Row("dry2") };
        var connection = await legacy.CreateDatabaseAsync(Ct, rows);
        var before = await AccountRowsAsync();

        var report = await _factory.ImportLegacyAsync(connection, Ct, dryRun: true);

        report.Should().BeEquivalentTo(new { Outcome = LegacyImportOutcome.DryRun, SourceRows = 3, Imported = 2, Updated = 1 });
        (await _factory.FindByLegacyIdAsync(rows[1].Id, Ct)).Should().BeNull();
        (await _factory.FindByLegacyIdAsync(rows[2].Id, Ct)).Should().BeNull();
        var unchanged = await _factory.FindByLegacyIdAsync(existing.Id, Ct);
        unchanged!.Id.Should().Be(existingId, "a dry run replaces nothing");
        (await ProfileAsync(existingId)).FirstName.Should().Be("Legacy");
        (await AccountRowsAsync()).Should().Be(before);
    }

    // Re-running updates what nobody has taken over in place (same id, new data) and never touches a taken-over account,
    // however it was taken over; an account whose legacy row is gone stays (I1: nothing is deleted).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("legacy password")]
    [InlineData("google")]
    [InlineData("reset")]
    public async Task Import_ReRun_UpdatesAccountsNotTakenOverAndKeepsTakenOverOnes(string takeover)
    {
        var taken = LegacyAccounts.Row("taken");
        var untaken = LegacyAccounts.Row("untaken");
        var gone = LegacyAccounts.Row("gone");
        var connection = await _factory.ImportAsync(legacy, Ct, taken, untaken, gone);
        var untakenId = (await _factory.FindByLegacyIdAsync(untaken.Id, Ct))!.Id;
        var takenId = (await _factory.FindByLegacyIdAsync(taken.Id, Ct))!.Id;
        await TakeOverAsync(taken, takeover);
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed'); DELETE FROM person WHERE id = {gone.Id}", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Imported = 0, Updated = 1, Kept = 1 });
        report.Orphaned.Should().BeGreaterThanOrEqualTo(1);
        (await _factory.FindByLegacyIdAsync(untaken.Id, Ct))!.Id.Should().Be(untakenId);
        (await ProfileAsync(untakenId)).FirstName.Should().Be("Changed");
        (await ProfileAsync(takenId)).FirstName.Should().Be("Legacy", "a taken-over account is never overwritten");
        (await _factory.FindByLegacyIdAsync(gone.Id, Ct)).Should().NotBeNull("nothing is deleted");
        (await _factory.LoginsOfAsync(takenId, Ct)).Should().Contain(l => l.LoginProvider == LoginProviders.Legacy && l.ProviderKey == taken.Id.ToString());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_DenyAccess_BannedWithTheLegacyReason()
    {
        var row = LegacyAccounts.Row("denied") with { DenyAccess = true, DenyReason = "Spam & abuse <reported>" };
        await _factory.ImportAsync(legacy, Ct, row);

        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);

        user.Should().BeEquivalentTo(new { Status = AccountStatus.Banned, BanReason = "Spam & abuse <reported>" });
    }

    // The mapping table of the report: status bits 1 not confirmed, 2 inactive, 8 guest, 128 informational; deleted rows
    // are skipped.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0, null, AccountStatus.Active, true)]
    [InlineData(1, null, AccountStatus.Active, false)]
    [InlineData(2, null, AccountStatus.Disabled, true)]
    [InlineData(3, null, AccountStatus.Disabled, false)]
    [InlineData(8, null, AccountStatus.Active, true)]
    [InlineData(128, null, AccountStatus.Active, true)]
    [InlineData(130, null, AccountStatus.Disabled, true)]
    [InlineData(0, 0, AccountStatus.Active, true)]
    public async Task Import_StatusFlags_MappedPerTheTable(int status, int? deleted, AccountStatus expected, bool confirmed)
    {
        var row = LegacyAccounts.Row("status") with { Status = status, Deleted = deleted };
        await _factory.ImportAsync(legacy, Ct, row);

        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);

        user.Should().BeEquivalentTo(new { Status = expected, EmailConfirmed = confirmed });
        user!.LegacyPasswordHash.Should().NotBeNullOrEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("deleted")]
    [InlineData("invalid email")]
    [InlineData("no user name")]
    public async Task Import_UnmappableRow_SkippedWithItsReason(string kind)
    {
        var row = kind switch
        {
            "deleted" => LegacyAccounts.Row("skip") with { Deleted = 1 },
            "invalid email" => LegacyAccounts.Row("skip") with { Email = "not an address" },
            _ => LegacyAccounts.Row("skip") with { UserName = "  " },
        };
        var connection = await legacy.CreateDatabaseAsync(Ct, row);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        var reason = kind switch
        {
            "deleted" => LegacySkipReasons.Deleted,
            "invalid email" => LegacySkipReasons.InvalidEmail,
            _ => LegacySkipReasons.MissingUserName,
        };
        report.Skipped.Should().Equal(new Dictionary<string, int> { [reason] = 1 });
        (await _factory.FindByLegacyIdAsync(row.Id, Ct)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImportedAccount_HasProfileUserRoleAndNoPerRowAudit()
    {
        var row = LegacyAccounts.Row("complete");
        await _factory.ImportAsync(legacy, Ct, row);
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);

        user.Should().BeEquivalentTo(new
        {
            ImportedOn = (DateTimeOffset?)_factory.Time.GetUtcNow(),
            TakenOverOn = (DateTimeOffset?)null,
            PasswordHash = (string?)null,
            CreatedBy = ActingUser.System,
            LockoutEnabled = true,
        });
        (await ProfileAsync(user!.Id)).Should().BeEquivalentTo(new { FirstName = "Legacy", FamilyName = "User" });
        (await _factory.WithDbContextAsync(db => db.UserRoles.CountAsync(r => r.UserId == user.Id, Ct))).Should().Be(1);
        (await _factory.AuditOfAsync(user.Id, Ct)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_RealRun_OneSummaryAuditEntryWithWhoModeCountsAndDuration_DryRunNone()
    {
        var connection = await legacy.CreateDatabaseAsync(Ct, LegacyAccounts.Row("audit"));
        var now = _factory.Time.GetUtcNow();

        var dry = await _factory.ImportLegacyAsync(connection, Ct, dryRun: true);
        var real = await _factory.ImportLegacyAsync(connection, Ct, pause: stage =>
        {
            if (stage == LegacyImportStage.BeforeTransaction)
            {
                _factory.Time.Advance(TimeSpan.FromMilliseconds(1500));
            }

            return Task.CompletedTask;
        });

        var runs = (await _factory.ImportRunsAsync(Ct)).Where(r => r.ObjectId == dry.RunId.ToString() || r.ObjectId == real.RunId.ToString()).ToList();
        runs.Should().ContainSingle("a dry run is read-only and records nothing");
        var run = runs.Single(r => r.ObjectId == real.RunId.ToString());
        run.Action.Should().Be("Run");
        runs.Should().AllSatisfy(r => r.UserId.Should().Be(ActingUser.System));
        run.OccurredOn.Should().Be(now + TimeSpan.FromMilliseconds(1500));
        run.Payload.Should().StartWith("{\"StartedBy\":\"test-operator\",\"DryRun\":false,\"Outcome\":\"Imported\",\"Counts\":{")
            .And.Contain("\"Imported\":1").And.Contain("\"DurationMilliseconds\":1500");
    }

    // Item 4: whatever is stored anywhere in the database, no column holds a legacy MD5 (hex in any case, or base64).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Database_AfterImportAndTakeover_NeverContainsAPlainMd5()
    {
        var rows = new[] { LegacyAccounts.Row("md5a"), LegacyAccounts.Row("md5b", LegacyAccounts.WeakPassword), LegacyAccounts.Row("md5c") };
        await _factory.ImportAsync(legacy, Ct, rows);
        await TakeOverAsync(rows[0], "legacy password");
        using (var browser = _factory.CreateBrowser())
        {
            (await browser.LoginAsync(rows[1].Email, rows[1].Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        var digests = rows
            .Select(r => LegacyPassword.Md5Hex(r.Password))
            .SelectMany(hex => new[] { hex, hex.ToUpperInvariant(), Convert.ToBase64String(Convert.FromHexString(hex)) })
            .ToList();
        var text = await AllTextAsync();

        text.Should().NotBeEmpty();
        foreach (var digest in digests)
        {
            text.Should().NotContain(value => value.Contains(digest, StringComparison.Ordinal));
        }
    }

    // Fails closed: any deny value other than empty or "0" bans, and an unexpected one is reported.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("1", AccountStatus.Banned, false)]
    [InlineData("yes", AccountStatus.Banned, true)]
    [InlineData("2", AccountStatus.Banned, true)]
    [InlineData("0", AccountStatus.Active, false)]
    [InlineData("", AccountStatus.Active, false)]
    public async Task Import_DenyFlagValue_AnythingButEmptyOrZeroBans(string value, AccountStatus expected, bool reported)
    {
        var row = LegacyAccounts.Row("denyvalue") with { DenyValue = value };
        var connection = await legacy.CreateDatabaseAsync(Ct, row);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Status.Should().Be(expected);
        report.Problems.Any(p => p.Kind == LegacyProblemKinds.UnexpectedDenyValue).Should().Be(reported);
    }

    // Decision Q2: a name or address typed with a combining accent is the same as the composed one (NFC).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_DecomposedAndComposedSpelling_SameNameStoredComposed()
    {
        var suffix = LegacyMySql.NextId();
        var decomposed = LegacyAccounts.Row("nfc") with { UserName = $"Müller{suffix}", FamilyName = "Müller" };
        var composed = LegacyAccounts.Row("nfc") with { UserName = $"Müller{suffix}" };
        var connection = await legacy.CreateDatabaseAsync(Ct, decomposed, composed);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Duplicates.Should().ContainSingle().Which.Should().BeEquivalentTo(new { LegacyId = composed.Id, Reason = LegacySkipReasons.DuplicateUserName });
        var user = await _factory.FindByLegacyIdAsync(decomposed.Id, Ct);
        user!.UserName.Should().Be($"Müller{suffix}").And.HaveLength(6 + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture).Length, "stored composed");
        (await ProfileAsync(user.Id)).FamilyName.Should().Be("Müller").And.HaveLength(6);
    }

    // Decision Q2: names equal except for accents stay two accounts, listed by id for a look by hand.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_UserNamesEqualExceptForAccents_BothImportedAndListed()
    {
        var suffix = LegacyMySql.NextId();
        var accented = LegacyAccounts.Row("accent") with { UserName = $"Müller{suffix}" };
        var plain = LegacyAccounts.Row("accent") with { UserName = $"muller{suffix}" };
        var connection = await legacy.CreateDatabaseAsync(Ct, accented, plain);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Imported.Should().Be(2);
        report.AccentVariants.Should().ContainSingle().Which.Should().Equal(accented.Id, plain.Id);
        report.ToText().Should().Contain($"legacy ids {accented.Id}, {plain.Id}");
    }

    // A kept row is counted as kept, never as written (and never as banned, imported or replaced).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ReRunWithKeptRow_MappingListsItAsKeptOnly()
    {
        var row = LegacyAccounts.Row("keptcount");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        await TakeOverAsync(row, "legacy password");

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Imported = 0, Updated = 0, Kept = 1 });
        report.Mapping.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Target = "kept", Count = 1 });
    }

    // Fix 6: an imported account whose owner confirmed the address is kept by a re-run, though not taken over.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ReRunAfterTheOwnerConfirmedTheAddress_AccountKept()
    {
        var row = LegacyAccounts.Row("confirmedkeep") with { Status = 1 };
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        using (var browser = _factory.CreateBrowser())
        {
            (await browser.PostAsJsonAsync("/api/account/confirm-email/resend", new { row.Email }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
            var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(row.Email, 1, Ct));
            (await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed')", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Kept.Should().Be(1);
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user.Should().BeEquivalentTo(new { KeepOnReimport = true, EmailConfirmed = true, TakenOverOn = (DateTimeOffset?)null });
        (await ProfileAsync(user!.Id)).FirstName.Should().Be("Legacy");
    }

    // P1b: cases and comments reference the account with Restrict, group rows cascade. I1: such an account is no longer
    // protected for it; it is refreshed in place and the rows stay.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("case")]
    [InlineData("comment")]
    [InlineData("member")]
    [InlineData("moderator")]
    public async Task Import_ReRunWithContentOrGroupRows_AccountRefreshedAndTheRowsStay(string link)
    {
        var row = LegacyAccounts.Row($"content{link}");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        var community = await _factory.CreateCommunityAsync(Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (_, author) = await _factory.SignedInClientAsync("author", Ct);
        switch (link)
        {
            case "case":
                await _factory.CreateCaseAsync(group.Id, userId, CaseState.Published, Ct);
                break;
            case "comment":
                var @case = await _factory.CreateCaseAsync(group.Id, author.Id, CaseState.Published, Ct);
                await _factory.AddCommentAsync(@case.Id, userId, "Text", _factory.Time.GetUtcNow(), Ct);
                break;
            case "member":
                await _factory.SaveAsync(db => db.GroupMembers.Add(GroupMember.Import(Guid.CreateVersion7(), group.Id, userId, _factory.Time.GetUtcNow())), Ct);
                break;
            default:
                await _factory.SaveAsync(db => db.GroupMembers.Add(GroupMember.Import(Guid.CreateVersion7(), group.Id, userId, GroupRole.Moderator, null)), Ct);
                break;
        }

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Imported = 0, Unchanged = 1, Kept = 0 });
        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id.Should().Be(userId);
        var rows = await _factory.WithDbContextAsync(async db =>
            await db.Cases.CountAsync(c => c.OwnerId == userId, Ct) + await db.Comments.CountAsync(c => c.AuthorId == userId, Ct)
            + await db.GroupMembers.CountAsync(m => m.UserId == userId, Ct));
        rows.Should().Be(1);
    }

    internal static async Task TakeOverAsync(ApiFactory factory, LegacyRow row, string takeover)
    {
        switch (takeover)
        {
            case "legacy password":
                using (var browser = factory.CreateBrowser())
                {
                    (await browser.LoginAsync(row.Email, row.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                }

                break;
            case "google":
                using (var browser = factory.CreateBrowser())
                {
                    (await browser.ExternalSignInAsync(FakeExternalIdentity.For(row.Email), Ct)).Headers.Location!.OriginalString.Should().Be("/cases");
                }

                break;
            default:
                using (var browser = factory.CreateBrowser())
                {
                    await browser.PostAsJsonAsync("/api/account/password/forgot", new { row.Email }, Ct);
                    var link = TestAccounts.LinkIn(await factory.ReceivedMailAsync(row.Email, 1, Ct));
                    (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct))
                        .StatusCode.Should().Be(HttpStatusCode.NoContent);
                }

                break;
        }
    }

    private Task TakeOverAsync(LegacyRow row, string takeover) => TakeOverAsync(_factory, row, takeover);

    private Task<UserProfile> ProfileAsync(Guid userId) =>
        _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == userId, Ct));

    private Task<int> AccountRowsAsync() =>
        _factory.WithDbContextAsync(async db =>
            await db.Users.CountAsync(Ct) + await db.UserProfiles.CountAsync(Ct) + await db.UserLogins.CountAsync(Ct) + await db.UserRoles.CountAsync(Ct));

    // Every text column of every table of the model, read through the provider's own names.
    private Task<List<string>> AllTextAsync() => _factory.WithDbContextAsync(async db =>
    {
        var values = new List<string>();
        var sql = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
        foreach (var entity in db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null))
        {
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            foreach (var property in entity.GetProperties().Where(p => p.ClrType == typeof(string)))
            {
                var column = sql.DelimitIdentifier(property.GetColumnName(table)!);
                var statement = $"SELECT {column} AS \"Value\" FROM {sql.DelimitIdentifier(table.Name, table.Schema)} WHERE {column} IS NOT NULL";
                values.AddRange(await db.Database.SqlQueryRaw<string>(statement).ToListAsync(Ct));
            }
        }

        return values;
    });

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteLegacyImportTests(SqliteApiFactory factory, LegacyMySql legacy)
    : LegacyImportTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLegacyImportTests(PostgresApiFactory factory, LegacyMySql legacy)
    : LegacyImportTests(factory, legacy), IClassFixture<PostgresApiFactory>;
