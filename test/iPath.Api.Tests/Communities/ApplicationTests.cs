using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Audit;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Communities;

// A6 through HTTP and Mailpit: registration for a community, applying to join, the admins' queue, granting, and the
// admin alert. Every test makes its own communities; terms are read as they are now, because tests of this class
// publish new versions.
public abstract class ApplicationTests(ApiFactory factory)
{
    private const string ReceivedSubjectStart = "Your application to ";
    private const string AlertSubject = "iPath: a new application to approve";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Done-when 2: from the front page (the default community). Only the confirm mail goes out now (fix 5).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_FrontPage_PendingApplicationToTheDefaultCommunityWithTheTermsAndOnlyTheConfirmMail()
    {
        var frontPage = await _factory.OpenFrontPageRegistrationAsync();
        await PublishTermsAsync(null, "# General");
        await PublishTermsAsync(frontPage.Id, "# Front page rules");
        var (general, own) = await CurrentVersionsAsync(frontPage.Id);
        var email = Mailpit.Recipient("front");
        var userName = TestAccounts.NewUserName("front");
        var now = _factory.Time.GetUtcNow();
        var alertsBefore = await AllAlertRowsAsync();

        var response = await RegisterAsync(email, userName, community: null, message: "Please let me in", general, own);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct));
        user.MustAcceptTerms.Should().BeFalse("a registration accepts the general terms on the way in");
        var application = await ApplicationOfAsync(frontPage.Id, user.Id);
        application.Should().BeEquivalentTo(new
        {
            Status = ApplicationStatus.Pending,
            Message = "Please let me in",
            GeneralTermsVersion = general,
            CommunityTermsVersion = own,
            AppliedOn = now,
            CreatedBy = ActingUser.Anonymous,
        });
        var acceptances = await AcceptancesAsync(user.Id);
        acceptances.Select(a => (a.CommunityId, a.Version, a.AcceptedOn))
            .Should().BeEquivalentTo(new[] { ((Guid?)null, general!.Value, now), ((Guid?)frontPage.Id, own!.Value, now) });
        (await _factory.AuditOfAsync(user.Id, Ct)).Select(e => e.Action).Should().BeEquivalentTo(["Registered", "TermsAccepted", "TermsAccepted"]);
        (await _factory.CommunityAuditAsync(frontPage.Id, Ct)).Should().ContainSingle(e => e.Action == "ApplicationSubmitted" && e.Payload.Contains(user.Id.ToString()));
        (await _factory.ReceivedMailAsync(email, 1, Ct)).Subject.Should().Be(TestAccounts.ConfirmSubject);
        await WaitForMailsSettledAsync(email);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == email, Ct))).Should().Be(1);
        (await AllAlertRowsAsync()).Should().Be(alertsBefore, "the admins hear of it only once the address is confirmed");
    }

    // Fix 5: the first confirmation of the address hands the registration's application on: the "received" mail, the
    // admin alert, and the queue. Before it, the queue does not list the applicant; confirming again sends nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ConfirmEmail_PendingRegistration_ReceivedMailAlertAndQueueOnlyFromTheFirstConfirmation()
    {
        var (community, admin) = await CommunityWithAdminAsync("Confirmed");
        var (general, own) = await CurrentVersionsAsync(community.Id);
        var email = Mailpit.Recipient("confirmed");
        (await RegisterAsync(email, TestAccounts.NewUserName("confirmed"), community.Slug, "hello", general, own)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));
        await WaitForMailsSettledAsync(email);
        (await AlertRowsAsync(admin.Account.Email)).Should().Be(0, "no alert before the address is confirmed");
        (await QueueAsync(admin.Client, community.Id)).Should().BeEmpty("an unconfirmed applicant is not listed");
        var browser = _factory.CreateBrowser();

        (await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.ReceivedMailAsync(email, 2, $"{ReceivedSubjectStart}{community.Name} was received", Ct)).Should().NotBeNull();
        (await _factory.ReceivedMailAsync(admin.Account.Email, 1, Ct)).Subject.Should().Be(AlertSubject);
        (await QueueAsync(admin.Client, community.Id)).Should().ContainSingle().Which.UserId.Should().Be(link.UserId);
        _factory.Time.Advance(TimeSpan.FromHours(2));
        (await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await WaitForMailsSettledAsync(email);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == email, Ct))).Should().Be(2, "confirming again sends nothing");
        (await AlertRowsAsync(admin.Account.Email)).Should().Be(1, "confirming again alerts nobody, even after the hour");
    }

    // Fix 6: the alert's hourly cap is exact when several registrants confirm and another account applies at the same
    // time: every one of them decides under the community's turn.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ConfirmEmail_SeveralAtOnceWithAnApplication_OneAlert()
    {
        var (community, admin) = await CommunityWithAdminAsync("Burst");
        var (general, own) = await CurrentVersionsAsync(community.Id);
        var registrants = new List<(string Email, MailLink Link)>();
        for (var i = 0; i < 4; i++)
        {
            var email = Mailpit.Recipient("burst");
            (await RegisterAsync(email, TestAccounts.NewUserName("burst"), community.Slug, null, general, own)).StatusCode.Should().Be(HttpStatusCode.Accepted);
            registrants.Add((email, TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct))));
        }

        var (applicant, _) = await _factory.SignedInClientAsync("burstapplicant", Ct);

        var responses = await Task.WhenAll(registrants
            .Select(r => _factory.CreateBrowser().PostAsJsonAsync("/api/account/confirm-email", new { r.Link.UserId, r.Link.Token }, Ct))
            .Append(ApplyAsync(applicant, community.Id)));

        var answers = await Task.WhenAll(responses.Select(async r => $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}"));
        responses[..4].Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.NoContent, string.Join("\n", answers));
        responses[4].StatusCode.Should().Be(HttpStatusCode.OK, string.Join("\n", answers));
        (await AlertRowsAsync(admin.Account.Email)).Should().Be(1, "at most one alert per admin, community and hour");
        foreach (var (email, _) in registrants)
        {
            (await _factory.ReceivedMailAsync(email, 2, $"{ReceivedSubjectStart}{community.Name} was received", Ct)).Should().NotBeNull();
        }
    }

    // Fix 1: the front-page registration names the default community's id, as the entry page does.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RegistrationPage_Open_NamesTheDefaultCommunityAndItsId()
    {
        var frontPage = await _factory.OpenFrontPageRegistrationAsync();

        var page = await _factory.CreateBrowser().GetFromJsonAsync<RegistrationPageDto>("/api/registration", AdminUserTests.JsonOptions, Ct);

        page!.Should().BeEquivalentTo(new { Open = true, Id = (Guid?)frontPage.Id, frontPage.Slug, frontPage.Name });
    }

    // Done-when 2: from /c/{slug}/register, in any spelling of the slug; the account works at once after confirmation,
    // and /me shows the application.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("exact")]
    [InlineData("upper case")]
    [InlineData("surrounding spaces")]
    public async Task Register_FromSlug_ApplicationToThatCommunityAndPendingInMe(string spelling)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Slugged", acceptsRegistrations: true);
        var slug = spelling switch
        {
            "upper case" => community.Slug.ToUpperInvariant(),
            "surrounding spaces" => $"  {community.Slug} ",
            _ => community.Slug,
        };
        var (general, own) = await CurrentVersionsAsync(community.Id);
        var email = Mailpit.Recipient("slug");

        (await RegisterAsync(email, TestAccounts.NewUserName("slug"), slug, null, general, own)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        var browser = await ConfirmAndSignInAsync(email);
        var me = await MeAsync(browser);
        me.PendingApplications.Should().ContainSingle().Which.Should().BeEquivalentTo(new { CommunityId = community.Id, community.Name, community.Slug });
        me.Memberships.Should().BeEmpty();
        (await browser.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "waiting for approval is no account state");
    }

    // Done-when 2: an existing address keeps the A3 answer; no application, the attempt mail to its owner.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_KnownAddress_SameAnswerNoApplicationAndTheAttemptMail()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Known", acceptsRegistrations: true);
        var (general, own) = await CurrentVersionsAsync(community.Id);
        var owner = await _factory.CreateAccountAsync("knownowner", Ct);

        var known = await RegisterAsync(owner.Email.ToUpperInvariant(), TestAccounts.NewUserName("known"), community.Slug, "hi", general, own);
        var unknown = await RegisterAsync(Mailpit.Recipient("unknown"), TestAccounts.NewUserName("unknown"), community.Slug, "hi", general, own);

        await AccountTests.AssertSameAnswerAsync(known, unknown);
        known.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == owner.Id, Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.TermsAcceptances.CountAsync(a => a.UserId == owner.Id, Ct))).Should().Be(0);
        var mail = await _factory.ReceivedMailAsync(owner.Email, 1, Ct);
        mail.Subject.Should().Be("Someone tried to register with your address");
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == owner.Email, Ct))).Should().Be(1);
    }

    // Done-when 2: a community that does not accept registrations, an address that is no community, and the front page
    // when the default community is closed or missing; the same answer for a known and an unknown address.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("closed slug", HttpStatusCode.Conflict, "Community.RegistrationClosed")]
    [InlineData("unknown slug", HttpStatusCode.NotFound, "Community.NotFound")]
    [InlineData("blank slug", HttpStatusCode.NotFound, "Community.NotFound")]
    [InlineData("closed default", HttpStatusCode.Conflict, "Community.RegistrationClosed")]
    [InlineData("no default", HttpStatusCode.Conflict, "Community.RegistrationClosed")]
    public async Task Register_NoOpenCommunity_RefusedAlikeForKnownAndNewAddressNothingCreated(string target, HttpStatusCode status, string code)
    {
        var frontPage = await _factory.OpenFrontPageRegistrationAsync();
        var closed = await _factory.CreateCommunityAsync(Ct, "Closed");
        var owner = await _factory.CreateAccountAsync("closedowner", Ct);
        var email = Mailpit.Recipient("closed");
        var slug = target switch
        {
            "closed slug" => closed.Slug,
            "unknown slug" => TestCommunities.NewSlug("nothing"),
            "blank slug" => "  ",
            _ => null,
        };
        var (general, _) = await CurrentVersionsAsync(frontPage.Id);
        await _factory.SetDefaultCommunityAsync(target == "closed default" ? closed.Id : target == "no default" ? null : frontPage.Id, Ct);
        try
        {
            var unknown = await RegisterAsync(email, TestAccounts.NewUserName("closed"), slug, null, general, null);
            var known = await RegisterAsync(owner.Email, TestAccounts.NewUserName("closedknown"), slug, null, general, null);

            await AccountTests.AssertProblemAsync(unknown, status, code);
            await AccountTests.AssertSameAnswerAsync(known, unknown);
            (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
            (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == email || m.Recipient == owner.Email, Ct))).Should().Be(0);
        }
        finally
        {
            await _factory.SetDefaultCommunityAsync(frontPage.Id, Ct);
        }
    }

    // Done-when 2: stale terms versions are refused, and the UI is told to show the current ones.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("old general")]
    [InlineData("old community")]
    [InlineData("missing general")]
    [InlineData("missing community")]
    [InlineData("invented community")]
    public async Task Register_StaleTermsVersions_409TermsOutdatedNothingCreated(string variant)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Terms", acceptsRegistrations: true);
        await PublishTermsAsync(null, "# General");
        await PublishTermsAsync(community.Id, "# Rules 1");
        await PublishTermsAsync(community.Id, "# Rules 2");
        var (general, own) = await CurrentVersionsAsync(community.Id);
        (int? General, int? Own) sent = variant switch
        {
            "old general" => (general - 1, own),
            "old community" => (general, own - 1),
            "missing general" => (null, own),
            "missing community" => (general, null),
            _ => (general, own + 1),
        };
        var email = Mailpit.Recipient("stale");
        var owner = await _factory.CreateAccountAsync("staleowner", Ct);

        var response = await RegisterAsync(email, TestAccounts.NewUserName("stale"), community.Slug, null, sent.General, sent.Own);
        var known = await RegisterAsync(owner.Email, TestAccounts.NewUserName("staleknown"), community.Slug, null, sent.General, sent.Own);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Terms.Outdated");
        await AccountTests.AssertSameAnswerAsync(known, response);
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
    }

    // Done-when 3: a signed-in non-member applies; the application, the acceptance, the mail, /me.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_NonMember_PendingApplicationAcceptanceMailAndMe()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Apply", acceptsRegistrations: true);
        await PublishTermsAsync(community.Id, "# Apply rules");
        var (client, account) = await _factory.SignedInClientAsync("applicant", Ct);
        var now = _factory.Time.GetUtcNow();

        var response = await ApplyAsync(client, community.Id, "I work in pathology");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<PendingApplicationDto>(Ct)).Should()
            .BeEquivalentTo(new PendingApplicationDto(community.Id, community.Name, community.Slug, now));
        (await ApplicationOfAsync(community.Id, account.Id)).Should().BeEquivalentTo(new
        {
            Status = ApplicationStatus.Pending,
            Message = "I work in pathology",
            AppliedOn = now,
            CreatedBy = account.Id.ToString(),
        });
        var (_, own) = await CurrentVersionsAsync(community.Id);
        (await AcceptancesAsync(account.Id)).Should().Contain(a => a.CommunityId == community.Id && a.Version == own);
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Should().ContainSingle(e => e.Action == "ApplicationSubmitted")
            .Which.UserId.Should().Be(account.Id.ToString());
        (await _factory.ReceivedMailAsync(account.Email, 1, Ct)).Subject.Should().Be($"{ReceivedSubjectStart}{community.Name} was received");
        (await MeAsync(client)).PendingApplications.Should().ContainSingle().Which.CommunityId.Should().Be(community.Id);
    }

    // Fix 1: "apply to join" built from API answers only: the entry page gives the id and the terms versions to accept.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_WithOnlyTheEntryPageAnswers_200Pending()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "EntryApply", acceptsRegistrations: true);
        await PublishTermsAsync(community.Id, "# Entry rules");
        var (client, account) = await _factory.SignedInClientAsync("entryapply", Ct);
        var entry = (await client.GetFromJsonAsync<EntryPageDto>($"/api/c/{community.Slug}", AdminUserTests.JsonOptions, Ct))!;

        var response = await client.PostAsJsonAsync(
            $"/api/communities/{entry.Id}/applications",
            new { message = (string?)null, generalTermsVersion = entry.GeneralTerms?.Version, communityTermsVersion = entry.CommunityTerms?.Version },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await ApplicationOfAsync(community.Id, account.Id)).Status.Should().Be(ApplicationStatus.Pending);
    }

    // Fix 2: one account applies to four communities and accepts the general terms at the same time, after a new general
    // version: every request is answered by its handler, and the new version is recorded once (never the unique index).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_ToSeveralCommunitiesWhileAcceptingTerms_EveryAnswerFromTheHandlerOneAcceptance()
    {
        for (var round = 0; round < 3; round++)
        {
            await PublishTermsAsync(null, $"# General round {round}");
            var (client, account) = await _factory.SignedInClientAsync("parallelmany", Ct);
            var communities = new List<Community>();
            for (var i = 0; i < 4; i++)
            {
                communities.Add(await _factory.CreateCommunityAsync(Ct, "ParallelMany", acceptsRegistrations: true));
            }

            var (general, _) = await CurrentVersionsAsync(communities[0].Id);
            var applies = communities.Select(c => client.PostAsJsonAsync(
                $"/api/communities/{c.Id}/applications",
                new { message = (string?)null, generalTermsVersion = general, communityTermsVersion = (int?)null },
                Ct));
            var accept = client.PostAsJsonAsync("/api/account/terms", new { version = general }, Ct);

            var responses = await Task.WhenAll(applies.Append(accept));

            var answers = await Task.WhenAll(responses.Select(async r => $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}"));
            answers.Should().NotContain(a => a.Contains("Conflict.UniqueViolation"));
            responses[..4].Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK, string.Join("\n", answers));
            responses[4].StatusCode.Should().Be(HttpStatusCode.NoContent, string.Join("\n", answers));
            (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == account.Id, Ct))).Should().Be(4);
            (await AcceptancesAsync(account.Id)).Where(a => a.CommunityId == null && a.Version == general).Should().ContainSingle();
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CommunityRole.Member)]
    [InlineData(CommunityRole.Admin)]
    public async Task Apply_Member_Refused409AlreadyMemberNothingCreated(CommunityRole role)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Members", acceptsRegistrations: true);
        var (client, account) = await _factory.SignedInClientAsync("member", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, role, Ct);

        var response = await ApplyAsync(client, community.Id);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Community.AlreadyMember");
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == account.Id, Ct))).Should().Be(0);
    }

    // Done-when 3: a repeat is answered like the first, also through another spelling of the community id.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_Repeated_AnsweredLikeTheFirstOneApplicationOneMail()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Repeat", acceptsRegistrations: true);
        var (client, account) = await _factory.SignedInClientAsync("repeat", Ct);
        var first = await ApplyAsync(client, community.Id, "first");
        _factory.Time.Advance(TimeSpan.FromMinutes(5));

        var again = await ApplyAsync(client, community.Id, "second", path: $"/api/communities/{community.Id.ToString().ToUpperInvariant()}/applications");

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await again.Content.ReadAsStringAsync(Ct)).Should().Be(await first.Content.ReadAsStringAsync(Ct));
        (await ApplicationOfAsync(community.Id, account.Id)).Message.Should().Be("first");
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(1);
    }

    // Done-when 3, attacker variations: a community that does not accept registrations, and one that does not exist.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false, HttpStatusCode.Conflict, "Community.RegistrationClosed")]
    [InlineData(true, HttpStatusCode.NotFound, "Community.NotFound")]
    public async Task Apply_NoOpenCommunity_RefusedNothingCreated(bool missing, HttpStatusCode status, string code)
    {
        var closed = await _factory.CreateCommunityAsync(Ct, "ClosedApply");
        var (client, account) = await _factory.SignedInClientAsync("closedapply", Ct);

        var response = await ApplyAsync(client, missing ? Guid.CreateVersion7() : closed.Id);

        await AccountTests.AssertProblemAsync(response, status, code);
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == account.Id, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_StaleCommunityTerms_409TermsOutdated()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "StaleApply", acceptsRegistrations: true);
        await PublishTermsAsync(community.Id, "# One");
        var (client, account) = await _factory.SignedInClientAsync("staleapply", Ct);
        var (general, own) = await CurrentVersionsAsync(community.Id);

        var response = await client.PostAsJsonAsync(
            $"/api/communities/{community.Id}/applications",
            new { generalTermsVersion = general, communityTermsVersion = own - 1 },
            Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Terms.Outdated");
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == account.Id, Ct))).Should().Be(0);
    }

    // Done-when 3, attacker variation: parallel duplicates (both spellings of the id) meet the handler's idempotent
    // answer, never the unique index.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_InParallel_OneApplicationOneMailAndTheSameAnswerForAll()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Parallel", acceptsRegistrations: true);
        var (client, account) = await _factory.SignedInClientAsync("parallel", Ct);
        var (general, own) = await CurrentVersionsAsync(community.Id);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => client.PostAsJsonAsync(
            $"/api/communities/{(i % 2 == 0 ? community.Id.ToString() : community.Id.ToString().ToUpperInvariant())}/applications",
            new { message = $"try {i}", generalTermsVersion = general, communityTermsVersion = own },
            Ct)));

        responses.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
        (await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync(Ct)))).Distinct().Should().ContainSingle();
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == account.Id, Ct))).Should().Be(1);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(1);
    }

    // Done-when 4: granting makes a member, mails "approved", and /me turns from pending to member; the audit names the
    // admin who granted it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Grant_Pending_MembershipApprovedMailAuditAndMeChanges()
    {
        var (community, admin) = await CommunityWithAdminAsync("Grant");
        var (client, account) = await _factory.SignedInClientAsync("granted", Ct);
        await ApplyAsync(client, community.Id);
        var application = await ApplicationOfAsync(community.Id, account.Id);
        (await MeAsync(client)).PendingApplications.Should().ContainSingle();
        _factory.Time.Advance(TimeSpan.FromMinutes(3));
        var now = _factory.Time.GetUtcNow();

        var response = await admin.Client.PostAsync($"/api/communities/{community.Id}/applications/{application.Id}/grant", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<ApplicationDto>(AdminUserTests.JsonOptions, Ct))!.Status.Should().Be(ApplicationStatus.Granted);
        (await _factory.MembershipAsync(community.Id, account.Id, Ct))!.Role.Should().Be(CommunityRole.Member);
        (await ApplicationOfAsync(community.Id, account.Id)).Should().BeEquivalentTo(new { Status = ApplicationStatus.Granted, GrantedOn = now });
        var me = await MeAsync(client);
        me.PendingApplications.Should().BeEmpty();
        me.Memberships.Should().ContainSingle().Which.Should().BeEquivalentTo(new { CommunityId = community.Id, Role = CommunityRole.Member });
        var approved = await _factory.ReceivedMailAsync(account.Email, 2, $"Welcome to {community.Name}", Ct);
        approved.Text.Should().Contain($"https://ipath.example.test/c/{community.Slug}");
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Should().ContainSingle(e => e.Action == "ApplicationGranted")
            .Which.Should().BeEquivalentTo(new { UserId = admin.Account.Id.ToString(), OccurredOn = now });
    }

    // Done-when 4 (default) and fix 3: an applicant who cannot act (the authorizer's rule) is not granted; nothing
    // changes, and the unconfirmed address gets no mail.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned, "Application.ApplicantBanned")]
    [InlineData(UnableToAct.Disabled, "Application.ApplicantDisabled")]
    [InlineData(UnableToAct.Unconfirmed, "Application.ApplicantUnconfirmed")]
    [InlineData(UnableToAct.Locked, "Application.ApplicantCannotAct")]
    [InlineData(UnableToAct.AwaitingTakeover, "Application.ApplicantCannotAct")]
    public async Task Grant_ApplicantWhoCannotAct_Refused409NothingChanges(UnableToAct state, string code)
    {
        var (community, admin) = await CommunityWithAdminAsync("Refuse");
        var (client, account) = await _factory.SignedInClientAsync("refused", Ct);
        await ApplyAsync(client, community.Id);
        var application = await ApplicationOfAsync(community.Id, account.Id);
        await _factory.MakeUnableToActAsync(account.Id, state);

        var response = await admin.Client.PostAsync($"/api/communities/{community.Id}/applications/{application.Id}/grant", null, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, code);
        (await _factory.MembershipAsync(community.Id, account.Id, Ct)).Should().BeNull();
        (await ApplicationOfAsync(community.Id, account.Id)).Status.Should().Be(ApplicationStatus.Pending);
        await WaitForMailsSettledAsync(account.Email);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(1, "only the received mail");
    }

    // The decision on the applicant is made again when a ban or an admin lock is saved between the grant's read and its
    // save: the grant renews the applicant's stamp, the save conflicts, and the re-run refuses.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned, "Application.ApplicantBanned")]
    [InlineData(UnableToAct.Locked, "Application.ApplicantCannotAct")]
    public async Task Grant_BanOrLockSavedMeanwhile_DecidedAgainAndRefused(UnableToAct state, string code)
    {
        var (community, admin) = await CommunityWithAdminAsync("Race");
        var (client, account) = await _factory.SignedInClientAsync("raced", Ct);
        await ApplyAsync(client, community.Id);
        var application = await ApplicationOfAsync(community.Id, account.Id);
        _factory.Faults.BeforeGrantSave(application.Id, () => _factory.MakeUnableToActAsync(account.Id, state));

        var response = await admin.Client.PostAsync($"/api/communities/{community.Id}/applications/{application.Id}/grant", null, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, code);
        (await _factory.MembershipAsync(community.Id, account.Id, Ct)).Should().BeNull();
    }

    // Fix 7: an admin of A cannot grant an application of B through A's address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Grant_ApplicationOfAnotherCommunityThroughOwnAddress_404NoMembership()
    {
        var (own, admin) = await CommunityWithAdminAsync("OwnGrant");
        var other = await _factory.CreateCommunityAsync(Ct, "OtherGrant", acceptsRegistrations: true);
        var (client, account) = await _factory.SignedInClientAsync("othergrant", Ct);
        await ApplyAsync(client, other.Id);
        var application = await ApplicationOfAsync(other.Id, account.Id);

        var response = await admin.Client.PostAsync($"/api/communities/{own.Id}/applications/{application.Id}/grant", null, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.NotFound, "Application.NotFound");
        (await _factory.MembershipAsync(other.Id, account.Id, Ct)).Should().BeNull();
        (await ApplicationOfAsync(other.Id, account.Id)).Status.Should().Be(ApplicationStatus.Pending);
    }

    // Done-when 4 (default): an applicant who became a member meanwhile; the grant closes the application, no mail.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Grant_ApplicantAlreadyMember_ClosedWithoutChangeOrMail()
    {
        var (community, admin) = await CommunityWithAdminAsync("Already");
        var (client, account) = await _factory.SignedInClientAsync("already", Ct);
        await ApplyAsync(client, community.Id);
        var application = await ApplicationOfAsync(community.Id, account.Id);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);

        var response = await admin.Client.PostAsync($"/api/communities/{community.Id}/applications/{application.Id}/grant", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ApplicationOfAsync(community.Id, account.Id)).Status.Should().Be(ApplicationStatus.Granted);
        (await _factory.WithDbContextAsync(db => db.CommunityMemberships.CountAsync(m => m.UserId == account.Id, Ct))).Should().Be(1);
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Should().ContainSingle(e => e.Action == "ApplicationGranted")
            .Which.Payload.Should().Contain("\"MembershipCreated\":false");
        await WaitForMailsSettledAsync(account.Email);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(1, "only the received mail");
    }

    // An admin who adds the applicant directly (or appoints them) closes the application too, so /me and the queue stop
    // showing it; the audit names that command and that it created the membership (fix 7).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(ApplicationGrantVia.AddMember)]
    [InlineData(ApplicationGrantVia.SetRole)]
    public async Task AddMember_ApplicantPending_ApplicationClosedAndTheAuditNamesTheCommand(string via)
    {
        var (community, admin) = await CommunityWithAdminAsync("Direct");
        var (client, account) = await _factory.SignedInClientAsync("direct", Ct);
        await ApplyAsync(client, community.Id);

        var (systemAdmin, _) = await _factory.SignedInClientAsync("directsys", Ct, Roles.Admin);

        var response = via == ApplicationGrantVia.AddMember
            ? await admin.Client.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { userId = account.Id }, Ct)
            : await systemAdmin.PutAsJsonAsync($"/api/communities/{community.Id}/members/{account.Id}/role", new { role = "Admin" }, Ct);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(Ct));
        (await ApplicationOfAsync(community.Id, account.Id)).Status.Should().Be(ApplicationStatus.Granted);
        (await MeAsync(client)).PendingApplications.Should().BeEmpty();
        (await QueueAsync(admin.Client, community.Id)).Should().BeEmpty();
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Should().ContainSingle(e => e.Action == "ApplicationGranted")
            .Which.Payload.Should().Contain("\"MembershipCreated\":true").And.Contain($"\"Via\":\"{via}\"");
    }

    // Done-when 4: two grants at once (community admin and system admin) make one membership and one mail.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Grant_InParallel_OneMembershipOneApprovedMail()
    {
        var (community, admin) = await CommunityWithAdminAsync("Double");
        var (systemAdmin, _) = await _factory.SignedInClientAsync("sysgrant", Ct, Roles.Admin);
        var (client, account) = await _factory.SignedInClientAsync("double", Ct);
        await ApplyAsync(client, community.Id);
        var application = await ApplicationOfAsync(community.Id, account.Id);
        var url = $"/api/communities/{community.Id}/applications/{application.Id}/grant";

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => (i % 2 == 0 ? admin.Client : systemAdmin).PostAsync(url, null, Ct)));

        responses.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
        (await _factory.WithDbContextAsync(db => db.CommunityMemberships.CountAsync(m => m.CommunityId == community.Id && m.UserId == account.Id, Ct))).Should().Be(1);
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Count(e => e.Action == "ApplicationGranted").Should().Be(1);
        await WaitForMailsSettledAsync(account.Email);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(2, "received and approved, once each");
    }

    // The queue: the community's pending applications with user name, names, profile basics, message and date; no email.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ListApplications_CommunityAdmin_PendingOnesWithProfileButNoEmail()
    {
        var (community, admin) = await CommunityWithAdminAsync("Queue");
        var (client, account) = await _factory.SignedInClientAsync("queued", Ct);
        await ApplyAsync(client, community.Id, "Hello admins");
        var (otherClient, other) = await _factory.SignedInClientAsync("queuedgranted", Ct);
        await ApplyAsync(otherClient, community.Id);
        var granted = await ApplicationOfAsync(community.Id, other.Id);
        await admin.Client.PostAsync($"/api/communities/{community.Id}/applications/{granted.Id}/grant", null, Ct);

        var response = await admin.Client.GetAsync($"/api/communities/{community.Id}/applications", Ct);

        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain(account.Email, "admins see who applied, not how to reach them");
        body.Should().NotContainEquivalentOf("accountStatus", "a ban is a system-level sanction (fix 7)");
        var queue = await QueueAsync(admin.Client, community.Id);
        queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            UserId = account.Id,
            account.UserName,
            FirstName = "Test",
            FamilyName = "Person",
            CanBeGranted = true,
            Message = "Hello admins",
            Status = ApplicationStatus.Pending,
        });
    }

    // Fix 7: the queue tells the community's admins only whether granting works, not why not (no account status).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    public async Task ListApplications_ApplicantWhoCannotAct_ListedAsNotGrantable(UnableToAct state)
    {
        var (community, admin) = await CommunityWithAdminAsync("QueueState");
        var (client, account) = await _factory.SignedInClientAsync("queuestate", Ct);
        await ApplyAsync(client, community.Id);
        await _factory.MakeUnableToActAsync(account.Id, state);

        var queue = await QueueAsync(admin.Client, community.Id);

        queue.Should().ContainSingle().Which.Should().BeEquivalentTo(new { UserId = account.Id, CanBeGranted = false });
    }

    // Done-when 4 and 5: the admin alert goes to the community's admins only, carries no content, and comes at most
    // once per hour.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_AlertToTheCommunityAdmins_ContentFreeAndOncePerHour()
    {
        var (community, admin) = await CommunityWithAdminAsync("Alert");
        var systemAdminAccount = await _factory.CreateAccountAsync("alertsys", Ct, roles: Roles.Admin);
        var marker = Guid.NewGuid().ToString("N")[..8];
        var (client, account) = await _factory.SignedInClientAsync($"alerted{marker}", Ct);
        var message = $"Secret message {marker}";

        await ApplyAsync(client, community.Id, message);

        var alert = await _factory.ReceivedMailAsync(admin.Account.Email, 1, Ct);
        alert.Subject.Should().Be(AlertSubject);
        alert.Text.Should().Contain($"https://ipath.example.test/c/{community.Slug}/applications");
        foreach (var personal in new[] { account.UserName, account.Email, marker, message, "Test", "Person", community.Name })
        {
            alert.Text.Should().NotContain(personal);
            alert.HTML.Should().NotContain(personal);
            alert.Subject.Should().NotContain(personal);
        }

        var (second, _) = await _factory.SignedInClientAsync("alertsecond", Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(59));
        await ApplyAsync(second, community.Id);
        (await AlertRowsAsync(admin.Account.Email)).Should().Be(1, "at most one per admin, community and hour");

        var (third, _) = await _factory.SignedInClientAsync("alertthird", Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(2));
        await ApplyAsync(third, community.Id);
        (await AlertRowsAsync(admin.Account.Email)).Should().Be(2, "an hour after the last alert, the next one goes out");
        (await AlertRowsAsync(systemAdminAccount.Email)).Should().Be(0, "the community has an admin of its own");
    }

    // Done-when 5: with no community admin who can act (here: a banned one), the alert goes to the system admins who can.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_NoCommunityAdminWhoCanAct_AlertGoesToTheSystemAdmins()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Fallback", acceptsRegistrations: true);
        var bannedAdmin = await _factory.CreateAccountAsync("bannedadmin", Ct);
        await _factory.AddMembershipAsync(community.Id, bannedAdmin.Id, CommunityRole.Admin, Ct);
        await _factory.SetStatusAsync(bannedAdmin.Id, AccountStatus.Banned, Ct);
        var systemAdmin = await _factory.CreateAccountAsync("fallbacksys", Ct, roles: Roles.Admin);
        var disabledSystemAdmin = await _factory.CreateAccountAsync("fallbackdisabled", Ct, roles: Roles.Admin);
        await _factory.SetStatusAsync(disabledSystemAdmin.Id, AccountStatus.Disabled, Ct);
        await _factory.KeepOnlyAdminsAsync(Ct, systemAdmin.Id, disabledSystemAdmin.Id);
        var (client, _) = await _factory.SignedInClientAsync("fallbackapplicant", Ct);

        await ApplyAsync(client, community.Id);

        (await _factory.ReceivedMailAsync(systemAdmin.Email, 1, Ct)).Subject.Should().Be(AlertSubject);
        (await AlertRowsAsync(bannedAdmin.Email)).Should().Be(0);
        (await AlertRowsAsync(disabledSystemAdmin.Email)).Should().Be(0);
    }

    // Done-when 7: registration with a message, confirmation, the admin alert, the grant and its mail, and an application
    // with a message write no personal data into the logs: no address, user name, names, message, link or mail text.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Flow_RegisterGrantApply_NoPersonalDataInLogs()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var (community, admin) = await CommunityWithAdminAsync("Logs");
        var second = await _factory.CreateCommunityAsync(Ct, "LogsSecond", acceptsRegistrations: true);
        var (general, own) = await CurrentVersionsAsync(community.Id);
        var logsBefore = _factory.Logs.Events.Count;
        var email = Mailpit.Recipient($"logs{marker}");
        var userName = TestAccounts.NewUserName($"logs{marker}");
        var (firstName, familyName) = ($"First{marker}", $"Family{marker}");
        var (registrationMessage, applyMessage) = ($"Registration message {marker}", $"Apply message {marker}");

        (await RegisterAsync(email, userName, community.Slug, registrationMessage, general, own, firstName, familyName)).StatusCode
            .Should().Be(HttpStatusCode.Accepted);
        var confirm = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));
        var browser = await ConfirmAndSignInAsync(email);
        var userId = confirm.UserId;
        var application = await ApplicationOfAsync(community.Id, userId);
        (await admin.Client.PostAsync($"/api/communities/{community.Id}/applications/{application.Id}/grant", null, Ct)).StatusCode
            .Should().Be(HttpStatusCode.OK);
        (await ApplyAsync(browser, second.Id, applyMessage)).StatusCode.Should().Be(HttpStatusCode.OK);
        var mails = (await _factory.ReceivedMailsAsync(email, 4, Ct)).Concat(await _factory.ReceivedMailsAsync(admin.Account.Email, 1, Ct)).ToList();
        await WaitForMailsSettledAsync(email);
        await WaitForMailsSettledAsync(admin.Account.Email);

        var events = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        events.Should().Contain(text => text.Contains("succeeded on attempt", StringComparison.Ordinal), "the worker's logs must be in the window");
        var forbidden = new[] { email, userName, firstName, familyName, registrationMessage, applyMessage, confirm.Token, confirm.Url }
            .Concat(mails.SelectMany(m => new[] { m.Text, m.HTML }));
        foreach (var secret in forbidden)
        {
            events.Should().NotContain(text => text.Contains(secret, StringComparison.OrdinalIgnoreCase), "no log may carry '{0}'", secret[..Math.Min(secret.Length, 40)]);
        }
    }

    private async Task<HttpResponseMessage> RegisterAsync(
        string email,
        string userName,
        string? community,
        string? message,
        int? general,
        int? own,
        string firstName = "Reg",
        string familyName = "Istrant") =>
        await _factory.CreateBrowser().PostAsJsonAsync(
            "/api/account/register",
            new
            {
                email,
                password = TestAccounts.Password,
                userName,
                firstName,
                familyName,
                community,
                message,
                generalTermsVersion = general,
                communityTermsVersion = own,
            },
            Ct);

    private async Task<HttpClient> ConfirmAndSignInAsync(string email)
    {
        var browser = _factory.CreateBrowser();
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));
        (await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.LoginAsync(email, TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return browser;
    }

    private async Task<HttpResponseMessage> ApplyAsync(HttpClient client, Guid communityId, string? message = null, string? path = null)
    {
        var (general, own) = await CurrentVersionsAsync(communityId);
        return await client.PostAsJsonAsync(
            path ?? $"/api/communities/{communityId}/applications",
            new { message, generalTermsVersion = general, communityTermsVersion = own },
            Ct);
    }

    private async Task<(Community Community, (HttpClient Client, TestAccount Account) Admin)> CommunityWithAdminAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix, acceptsRegistrations: true);
        var admin = await _factory.SignedInClientAsync($"{prefix.ToLowerInvariant()}admin", Ct);
        await _factory.AddMembershipAsync(community.Id, admin.Account.Id, CommunityRole.Admin, Ct);
        return (community, admin);
    }

    private async Task<MyAccountDto> MeAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MyAccountDto>("/api/account/me", AdminUserTests.JsonOptions, Ct))!;

    private async Task<List<ApplicationDto>> QueueAsync(HttpClient client, Guid communityId) =>
        (await client.GetFromJsonAsync<List<ApplicationDto>>($"/api/communities/{communityId}/applications", AdminUserTests.JsonOptions, Ct))!;

    private async Task<(int? General, int? Own)> CurrentVersionsAsync(Guid communityId)
    {
        var scope = TermsVersion.ScopeKeyOf(communityId);
        return await _factory.WithDbContextAsync(async db => (
            await db.TermsVersions.Where(t => t.ScopeKey == TermsVersion.GeneralScope).MaxAsync(t => (int?)t.Version, Ct),
            await db.TermsVersions.Where(t => t.ScopeKey == scope).MaxAsync(t => (int?)t.Version, Ct)));
    }

    private async Task PublishTermsAsync(Guid? communityId, string text)
    {
        var scope = TermsVersion.ScopeKeyOf(communityId);
        var latest = await _factory.WithDbContextAsync(db => db.TermsVersions.Where(t => t.ScopeKey == scope).MaxAsync(t => (int?)t.Version, Ct)) ?? 0;
        var terms = TermsVersion.Create(Guid.CreateVersion7(), communityId, latest + 1, text, _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(db => db.TermsVersions.Add(terms), Ct);
    }

    private Task<CommunityApplication> ApplicationOfAsync(Guid communityId, Guid userId) =>
        _factory.WithDbContextAsync(db => db.CommunityApplications.AsNoTracking().SingleAsync(a => a.CommunityId == communityId && a.UserId == userId, Ct));

    private Task<List<TermsAcceptance>> AcceptancesAsync(Guid userId) =>
        _factory.WithDbContextAsync(db => db.TermsAcceptances.AsNoTracking().Where(a => a.UserId == userId).ToListAsync(Ct));

    private Task<int> AllAlertRowsAsync() =>
        _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.TemplateName == NewApplicationAlertMail.TemplateName, Ct));

    private Task<int> AlertRowsAsync(string recipient) =>
        _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == recipient && m.TemplateName == NewApplicationAlertMail.TemplateName, Ct));

    // The mail rows are written with the change; this only makes sure the count is not read before a late extra row.
    private async Task WaitForMailsSettledAsync(string recipient)
    {
        foreach (var row in await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().Where(m => m.Recipient == recipient).ToListAsync(Ct)))
        {
            await _factory.WaitForMailAsync(row.Id, m => m.Status == JobStatus.Succeeded, TimeSpan.FromSeconds(60), Ct);
        }
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteApplicationTests(SqliteApiFactory factory) : ApplicationTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresApplicationTests(PostgresApiFactory factory) : ApplicationTests(factory), IClassFixture<PostgresApiFactory>;
