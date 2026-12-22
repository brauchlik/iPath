using System.Collections.Concurrent;
using System.Net;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Content;
using iPath.Domain.ErrorLog;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using iPath.Domain.UserFeedback;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// Done-when item 2: every endpoint of A5 against the actors that carry a rule on it (AuthorizationMatrix.ActorsFor), through HTTP. Each case gets its own community, target users and
// memberships, so an allowed call changes only its own scene; a refused one must change nothing (no audit entry).
public abstract class AuthorizationMatrixTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Actors>> ActorsByHost = new();

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected async Task EndpointAnswersAsTheMatrixSaysAsync(string endpoint, MatrixActor actor)
    {
        var scene = await SceneAsync(endpoint, actor);
        var auditBefore = await AuditCountAsync();

        var response = await SendAsync(endpoint, actor, scene);

        var expected = AuthorizationMatrix.Expected(endpoint, actor);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var refused = expected is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            || (expected == HttpStatusCode.NotFound
                && (AuthorizationMatrix.Endpoints[endpoint].Allowed & (Allowed.ContentReader | Allowed.ContentWriter)) != 0);
        if (refused)
        {
            (await AuditCountAsync()).Should().Be(auditBefore, "a refused request changes nothing");
        }
    }

    protected async Task MissingTargetAnswersAsTheMatrixSaysAsync(string endpoint, MatrixActor actor)
    {
        var scene = await SceneAsync(endpoint, actor);
        var missing = AuthorizationMatrix.MissingIsTheCommunity(endpoint) || endpoint == "settings.save"
            ? scene with { Community = Guid.CreateVersion7() }
            : scene with
            {
                User = Guid.CreateVersion7(),
                Admin = Guid.CreateVersion7(),
                Joiner = Guid.CreateVersion7(),
                Slug = TestCommunities.NewSlug("missing"),
                Application = Guid.CreateVersion7(),
                Group = Guid.CreateVersion7(),
                OwnGroup = Guid.CreateVersion7(),
                Case = Guid.CreateVersion7(),
                Image = Guid.CreateVersion7(),
                Slide = Guid.CreateVersion7(),
                Pdf = Guid.CreateVersion7(),
                Run = Guid.CreateVersion7(),
                ErrorEntry = Guid.CreateVersion7(),
                Comment = Guid.CreateVersion7(),
                Trashed = Guid.CreateVersion7(),
                ApiToken = Guid.CreateVersion7(),
                Questionnaire = Guid.CreateVersion7(),
                QuestionnaireFhirId = TestQuestionnaires.NewId("missing"),
                News = Guid.CreateVersion7(),
                PageName = $"missing-{Guid.NewGuid():N}"[..20],
            };

        var response = await SendAsync(endpoint, actor, missing);

        response.StatusCode.Should().Be(AuthorizationMatrix.ExpectedForMissingTarget(endpoint, actor), await response.Content.ReadAsStringAsync(Ct));
    }

    private sealed record Actors(Dictionary<MatrixActor, (HttpClient Client, Guid Id)> SignedIn, Guid OtherCommunity);

    // Community: the case's own community (it accepts registrations). User: a member of it (role Member, global role
    // Developer). Admin: another admin of it. Joiner: an account that is in no community, with a pending application
    // (Application) to this one. GeneralTerms: the current general terms version, which an application must name.
    private sealed record Scene(
        Guid Community,
        string CommunityName,
        Guid User,
        Guid Admin,
        Guid Joiner,
        string Slug,
        Guid Application,
        int? GeneralTerms)
    {
        // P1a content, only for the endpoints that need it: an Inherit group with a published case owned by User and its
        // image (no blob: the placeholder), and an Own group with User as a member; Admin moderates Group.
        public Guid Group { get; init; }

        public Guid OwnGroup { get; init; }

        public Guid Case { get; init; }

        public Guid Image { get; init; }

        public Guid Folder { get; init; }

        public Guid Slide { get; init; }

        public Guid Pdf { get; init; }

        // P1b: a legacy import run (no job; it reads as failed).
        public Guid Run { get; init; }

        // ERRLOG1: an error log row.
        public Guid ErrorEntry { get; init; }

        // CE1: the case's version, which an edit names.
        public int CaseVersion { get; init; }

        // D1: a locked comment of User on Case; a draft of User in the trash.
        public Guid Comment { get; init; }

        public Guid Trashed { get; init; }

        // TOKEN1: an API token row.
        public Guid ApiToken { get; init; }

        // W1: the General form of the community (seeded and linked), the target of a case response.
        public Guid Form { get; init; }

        // Q1: a questionnaire and its FHIR id.
        public Guid Questionnaire { get; init; }

        public string QuestionnaireFhirId { get; init; } = string.Empty;

        // CT1: a public news item and a page.
        public Guid News { get; init; }

        public string PageName { get; init; } = string.Empty;
    }

    private async Task<Scene> SceneAsync(string endpoint, MatrixActor actor)
    {
        if (endpoint.StartsWith("mail.", StringComparison.Ordinal))
        {
            // The pause is host-wide state: send-now answers 409 while it is on, so every mail row starts from "running".
            await _factory.SaveAsync(db => db.SystemSettings.SingleOrDefault()?.ResumeSending(_factory.Time.GetUtcNow()), Ct);
        }

        var actors = await ActorsByHost.GetOrAdd(_factory, f => CreateActorsAsync(f));
        var community = await _factory.CreateCommunityAsync(Ct, "Matrix", acceptsRegistrations: true);
        var user = await _factory.CreateAccountAsync("target", Ct, password: null, roles: Roles.Developer);
        var admin = await _factory.CreateAccountAsync("targetadmin", Ct, password: null);
        var joiner = await _factory.CreateAccountAsync("joiner", Ct, password: null);
        await _factory.AddMembershipAsync(community.Id, user.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, admin.Id, CommunityRole.Admin, Ct);
        if (actor is MatrixActor.CommunityAdminOwn or MatrixActor.CommunityMember)
        {
            var role = actor == MatrixActor.CommunityMember ? CommunityRole.Member : CommunityRole.Admin;
            await _factory.AddMembershipAsync(community.Id, actors.SignedIn[actor].Id, role, Ct);
        }

        switch (endpoint)
        {
            case "users.reactivate":
                await _factory.SetStatusAsync(user.Id, AccountStatus.Disabled, Ct);
                break;
            case "users.unban":
                await _factory.SetStatusAsync(user.Id, AccountStatus.Banned, Ct);
                break;
        }

        var application = CommunityApplication.Submit(Guid.CreateVersion7(), community.Id, joiner.Id, "Matrix", null, null, _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.CommunityApplications.Add(application), Ct);
        var generalTerms = await _factory.WithDbContextAsync(db => db.TermsVersions
            .Where(t => t.ScopeKey == TermsVersion.GeneralScope)
            .MaxAsync(t => (int?)t.Version, Ct));
        var scene = new Scene(community.Id, community.Name, user.Id, admin.Id, joiner.Id, community.Slug, application.Id, generalTerms);
        if (endpoint == "legacy.run")
        {
            var run = LegacyImportRun.Start(Guid.CreateVersion7(), 1, user.Id, _factory.Time.GetUtcNow());
            await _factory.SaveAsync(db => db.LegacyImportRuns.Add(run), Ct);
            return scene with { Run = run.Id };
        }

        if (endpoint == "errors.get")
        {
            var entry = new ErrorLogEntry(Guid.CreateVersion7(), _factory.Time.GetUtcNow(), "Error", "Matrix error", null, null, null, null, null, null, null, 1);
            await _factory.SaveAsync(db => db.ErrorLogEntries.Add(entry), Ct);
            return scene with { ErrorEntry = entry.Id };
        }

        if (AuthorizationMatrix.Endpoints[endpoint].Route.Contains("{questionnaire}", StringComparison.Ordinal))
        {
            var fhirId = TestQuestionnaires.NewId("matrix");
            var questionnaire = await TestQuestionnaires.SeedAsync(_factory, fhirId, Ct);
            if (endpoint.StartsWith("communities.", StringComparison.Ordinal))
            {
                await TestQuestionnaires.LinkToCommunityAsync(_factory, community.Id, questionnaire, Domain.Questionnaires.QuestionnaireUsage.CaseDescription, Ct);
            }

            return scene with { Questionnaire = questionnaire, QuestionnaireFhirId = fhirId };
        }

        if (endpoint == "feedback.export")
        {
            await _factory.SaveAsync(db => db.Feedback.Add(Feedback.Create(Guid.CreateVersion7(), actors.SignedIn[MatrixActor.User].Id, "Matrix feedback", "{}", _factory.Time.GetUtcNow())), Ct);
            return scene;
        }

        if (endpoint.StartsWith("news.", StringComparison.Ordinal) || endpoint.StartsWith("pages.", StringComparison.Ordinal))
        {
            var news = News.Create(Guid.CreateVersion7(), News.Validate(new NewsValues("Matrix news", "Text", NewsAudience.Public, null, false)).Value, null, _factory.Time.GetUtcNow());
            var page = Page.Create(Guid.CreateVersion7(), $"matrix-{Guid.NewGuid():N}"[..20], "Matrix page", "Text", _factory.Time.GetUtcNow());
            await _factory.SaveAsync(db =>
            {
                db.News.Add(news);
                db.Pages.Add(page);
            }, Ct);
            return scene with { News = news.Id, PageName = page.Name };
        }

        if (endpoint is "apitokens.revoke" or "apitokens.log")
        {
            return scene with { ApiToken = (await _factory.SeedApiTokenAsync(user.Id, TestApiTokens.AllScopes, Ct)).Id };
        }

        if (endpoint == "trash.purge")
        {
            var trashGroup = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
            var draft = await _factory.CreateCaseAsync(trashGroup.Id, user.Id, CaseState.Draft, Ct);
            await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == draft.Id).MoveToTrash(0, _factory.Time.GetUtcNow()), Ct);
            return scene with { Trashed = draft.Id };
        }

        if (!AuthorizationMatrix.NeedsContent(endpoint))
        {
            return scene;
        }

        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var ownGroup = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(ownGroup.Id, user.Id, Ct);
        await _factory.AssignModeratorAsync(group.Id, admin.Id, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, user.Id, CaseState.Published, Ct);
        var image = await _factory.AddImageAsync(@case.Id, 0, "matrix.png", "image/png", TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 8, 8), Ct);
        var comment = await _factory.AddCommentAsync(@case.Id, user.Id, "Matrix opinion", _factory.Time.GetUtcNow(), Ct);
        if (endpoint == "cases.hidden-opinions")
        {
            await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        }

        var form = Guid.Empty;
        if (endpoint is "cases.responses.put" or "cases.responses.delete")
        {
            form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("matrix"), Ct);
            await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == community.Id).SetGeneralForm(form, _factory.Time.GetUtcNow()), Ct);
        }

        var folder = endpoint.StartsWith("cases.folders.", StringComparison.Ordinal) ? await _factory.AddFolderAsync(@case.Id, 5, "Matrix folder", Ct) : null;
        var slide = endpoint.StartsWith("files.", StringComparison.Ordinal) ? await _factory.AddSlideAsync(@case.Id, WsiContent.DziZip(), Ct) : null;
        var pdf = endpoint == "files.preview" ? await _factory.AddPlainFileAsync(@case.Id, WsiContent.Text("%PDF-1.4\n%%EOF\n"), Ct, "report.pdf", "application/pdf") : null;
        return scene with { Pdf = pdf?.Id ?? Guid.Empty, Group = group.Id, OwnGroup = ownGroup.Id, Case = @case.Id, Image = image.Id, Folder = folder?.Id ?? Guid.Empty, Slide = slide?.Id ?? Guid.Empty, CaseVersion = @case.Version, Comment = comment.Id, Form = form };
    }

    private async Task<HttpResponseMessage> SendAsync(string endpoint, MatrixActor actor, Scene scene)
    {
        var entry = AuthorizationMatrix.Endpoints[endpoint];
        var url = entry.Route
            .Replace("{user}", scene.User.ToString(), StringComparison.Ordinal)
            .Replace("{admin}", scene.Admin.ToString(), StringComparison.Ordinal)
            .Replace("{community}", scene.Community.ToString(), StringComparison.Ordinal)
            .Replace("{slug}", scene.Slug, StringComparison.Ordinal)
            .Replace("{news}", scene.News.ToString(), StringComparison.Ordinal)
            .Replace("{page}", scene.PageName, StringComparison.Ordinal)
            .Replace("{application}", scene.Application.ToString(), StringComparison.Ordinal)
            .Replace("{group}", scene.Group.ToString(), StringComparison.Ordinal)
            .Replace("{owngroup}", scene.OwnGroup.ToString(), StringComparison.Ordinal)
            .Replace("{case}", scene.Case.ToString(), StringComparison.Ordinal)
            .Replace("{image}", scene.Image.ToString(), StringComparison.Ordinal)
            .Replace("{folder}", scene.Folder.ToString(), StringComparison.Ordinal)
            .Replace("{slide}", scene.Slide.ToString(), StringComparison.Ordinal)
            .Replace("{pdf}", scene.Pdf.ToString(), StringComparison.Ordinal)
            .Replace("{run}", scene.Run.ToString(), StringComparison.Ordinal)
            .Replace("{errorentry}", scene.ErrorEntry.ToString(), StringComparison.Ordinal)
            .Replace("{comment}", scene.Comment.ToString(), StringComparison.Ordinal)
            .Replace("{trashed}", scene.Trashed.ToString(), StringComparison.Ordinal)
            .Replace("{apitoken}", scene.ApiToken.ToString(), StringComparison.Ordinal)
            .Replace("{form}", scene.Form.ToString(), StringComparison.Ordinal)
            .Replace("{caseversion}", scene.CaseVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{questionnaire}", scene.Questionnaire.ToString(), StringComparison.Ordinal);
        var communityVersion = endpoint.StartsWith("communities.edit", StringComparison.Ordinal) || endpoint is "communities.questionnaire-links.put" or "communities.questionnaire-links.text" or "communities.value-sets.put"
            ? await _factory.WithDbContextAsync(db => db.Communities.Where(c => c.Id == scene.Community).Select(c => c.Version).SingleOrDefaultAsync(Ct))
            : 0;
        var groupVersion = endpoint is "groups.settings" or "groups.questionnaire-links.put"
            ? await _factory.WithDbContextAsync(db => db.Groups.Where(g => g.Id == scene.Group).Select(g => g.Version).SingleOrDefaultAsync(Ct))
            : 0;
        var profileVersion = endpoint == "users.profile.put"
            ? VersionToken.Of(await _factory.WithDbContextAsync(db => db.UserProfiles.Where(p => p.Id == scene.User).Select(p => p.ModifiedOn).SingleOrDefaultAsync(Ct)))
            : "0";
        var settingsToken = endpoint is "settings.save" or "mail.settings.save" or "sign-in.google.save" or "sign-in.oidc.save" or "push.save" or "storage.profile.save" or "storage.profile.remove" or "storage.default" or "emailimport.mailbox.save" or "emailimport.mailbox.remove"
            ? await _factory.WithDbContextAsync(async db => (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(Ct))?.Version ?? "0")
            : "0";
        url = url.Replace("{version}", settingsToken, StringComparison.Ordinal);
        var newsVersion = endpoint == "news.edit"
            ? VersionToken.Of(await _factory.WithDbContextAsync(db => db.News.Where(n => n.Id == scene.News).Select(n => n.ModifiedOn).SingleOrDefaultAsync(Ct)))
            : "0";
        var pageVersion = endpoint == "pages.edit"
            ? VersionToken.Of(await _factory.WithDbContextAsync(db => db.Pages.Where(p => p.Name == scene.PageName).Select(p => p.ModifiedOn).SingleOrDefaultAsync(Ct)))
            : "0";
        object? body = endpoint switch
        {
            "apitokens.create" => new { name = $"Matrix {Guid.NewGuid():N}", scopes = new[] { "questionnaires:read" }, expiresInDays = (int?)30 },
            "news.create" => new { title = "Matrix news", body = "Text", audience = "Public", communityId = (Guid?)null, pinned = false },
            "news.edit" => new { version = newsVersion, title = "Matrix news edited", body = "Text", audience = "Public", communityId = (Guid?)null, pinned = false },
            "pages.create" => new { name = $"matrix-{Guid.NewGuid():N}"[..20], title = "Matrix page", body = "Text" },
            "pages.edit" => new { version = pageVersion, title = "Matrix page edited", body = "Text" },
            "users.search" or "users.counts" => new { text = "target" },
            "users.profile.put" => new { version = profileVersion, firstName = "Matrix", familyName = "Edit" },
            "users.group-memberships.search" or "users.community-memberships.search" or "communities.member-rows.search" or "groups.member-rows.search" => new { },
            "users.group-memberships.set" or "users.community-memberships.set" or "communities.member-rows.set" or "groups.member-rows.set" => new { items = Array.Empty<object>() },
            "users.group-choices" or "users.community-choices" or "communities.member-candidates" or "groups.member-candidates" => new { text = "abc" },
            "users.username" => new { userName = TestAccounts.NewUserName("renamed") },
            "users.email" or "users.reactivate" => new { email = Mailpit.Recipient("newaddress") },
            "users.ban" or "users.unban" => new { reason = "Matrix reason" },
            "users.password" => new { password = TestAccounts.OtherPassword },
            "communities.create" => new { name = TestCommunities.NewName("Created"), slug = TestCommunities.NewSlug() },
            "communities.edit" => new { version = communityVersion, commentGraceMinutes = (int?)null, storageProfile = (string?)null, name = TestCommunities.NewName("Edited"), description = "Edited", slug = (string?)null, portalText = (string?)null, acceptsRegistrations = false },
            "communities.edit-slug" => new { version = communityVersion, commentGraceMinutes = (int?)null, storageProfile = (string?)null, name = scene.CommunityName, description = (string?)null, slug = TestCommunities.NewSlug("moved"), portalText = (string?)null, acceptsRegistrations = false },
            "members.add" => new { userId = scene.Joiner },
            "members.appoint-admin" => new { role = "Admin" },
            "terms.general.publish" or "terms.community.publish" => new { text = "# Terms" },
            "settings.save" => new { version = settingsToken, defaultCommunityId = scene.Community, contactAddress = (string?)null, draftRetentionDays = 30, eventLogRetentionDays = 365, readOnly = false, readOnlyMessage = (string?)null, activeLanguages = (string[]?)null, adminSetsImportedPasswords = false },
            "groups.settings" => new { version = groupVersion, description = "Matrix settings description" },
            "events.search" or "events.counts" or "errors.search" or "mail.log.search" or "mail.log.counts" or "sync" => new { },
            "mail.settings.save" => new { version = settingsToken, host = (string?)null, port = (int?)null, security = (string?)null, userName = (string?)null, fromAddress = (string?)null, fromName = (string?)null, replyTo = (string?)null },
            "mail.test" => new { message = "Matrix test mail" },
            "sign-in.google.save" => new { version = settingsToken, enabled = false, clientId = (string?)null },
            "sign-in.oidc.save" => new { version = settingsToken, enabled = false, authority = (string?)null, clientId = (string?)null },
            "push.save" => new { version = settingsToken, enabled = false, projectId = (string?)null },
            "storage.profile.save" => new { version = settingsToken, type = "FileSystem", fields = new { root = Path.Combine(Path.GetTempPath(), "ipath-matrix-storage") } },
            "storage.default" => new { version = settingsToken, profileId = (string?)null },
            "emailimport.mailbox.save" => new { version = settingsToken, name = (string?)null, host = (string?)null, port = (int?)null, security = (string?)null, userName = (string?)null, afterImport = (string?)null, defaultGroupId = (Guid?)null, lookBackDays = (int?)null, publishDirectly = (bool?)null, requireSenderCheck = (bool?)null, maxAttachmentMb = (int?)null, maxAttachments = (int?)null, enabled = (bool?)null },
            "emailimport.log.search" or "emailimport.log.counts" => new { },
            "storage.profile.communities" => new { communityIds = Array.Empty<Guid>() },
            "storage.check" => new { id = "matrix-scratch", type = "FileSystem", fields = new { root = Path.Combine(Path.GetTempPath(), "ipath-matrix-storage") } },
            "applications.apply" => new { message = "Matrix", generalTermsVersion = scene.GeneralTerms, communityTermsVersion = (int?)null },
            "groups.create" => new { name = TestCommunities.NewName("Group"), membershipMode = "Own" },
            "cases.comment" => new { text = "Matrix comment" },
            "users.message" => new { text = "Matrix message" },
            "feedback.send" => new { text = "Matrix feedback", context = new { commit = "abc1234" } },
            "feedback.search" => new { text = "Matrix" },
            "feedback.export" => new { ids = (Guid[]?)null },
            "feedback.delete" => new { ids = Array.Empty<Guid>() },
            "groups.name" => new { name = "Matrix group name" },
            "groups.description" => new { description = "Matrix description" },
            "groups.blind-opinions" => new { mode = "Default" },
            "cases.create" or "cases.create.own-group" => new { title = "Matrix case" },
            "cases.edit" => new { version = scene.CaseVersion, title = "Matrix edit" },
            "cases.publish" => new { version = scene.CaseVersion },
            "communities.general-form.set" => new { questionnaireId = (Guid?)null },
            "communities.questionnaire-links.put" => new { version = communityVersion, usage = "Annotation", links = Array.Empty<object>() },
            "communities.questionnaire-links.text" => new { version = communityVersion, textMode = "Template", templates = new[] { new { language = "en", text = "Matrix {q}" } } },
            "communities.value-sets.put" => new { version = communityVersion, morphology = (string?)null, topography = (string?)null },
            "groups.questionnaire-links.put" => new { version = groupVersion, usage = "Annotation", links = Array.Empty<object>() },
            "groups.case-template" => new { text = "Matrix template" },
            "groups.case-types" => new { caseTypes = new[] { "Matrix type" } },
            "cases.body-site" => new { version = scene.CaseVersion, code = "C77.3" },
            "case-template-preview" => new { communityId = scene.Community, lang = "en" },
            "cases.responses.put" => new { version = scene.CaseVersion, response = new { resourceType = "QuestionnaireResponse", status = "in-progress" } },
            "cases.images.order" => new { imageIds = new[] { scene.Image } },
            "cases.folders.create" => new { title = "Matrix folder" },
            "cases.folders.order" => new { imageIds = Array.Empty<Guid>() },
            "cases.documents.edit" => new { title = "Matrix title", description = "Matrix description" },
            "cases.comment.edit" => new { text = "Matrix edit" },
            "groups.comment-types" or "communities.comment-types" => new { active = true },
            "communities.task-settings" => new { strategy = "Moderated", timeoutHours = 24, maxAttempts = 3 },
            "settings.comment-grace" => new { minutes = 30 },
            "questionnaires.settings" => new { revision = 0, name = "Matrix form", usage = "Annotation", bodySites = new[] { "C77" }, textMode = "Template", templates = new[] { new { language = "en", text = "Matrix {a}" } } },
            "questionnaires.active" => new { active = true },
            _ => null,
        };

        using var anonymous = _factory.CreateBrowser();
        var client = actor == MatrixActor.Anonymous ? anonymous : (await ActorsByHost[_factory]).SignedIn[actor].Client;
        if (endpoint == "cases.images.upload")
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16)), "file", "matrix.png");
            return await client.PostAsync(url, form, Ct);
        }

        if (endpoint is "questionnaires.create" or "questionnaires.version.add")
        {
            var id = endpoint == "questionnaires.create" ? TestQuestionnaires.NewId("created") : scene.QuestionnaireFhirId;
            using var form = TestQuestionnaires.Upload(TestQuestionnaires.Fhir(id));
            return await client.PostAsync(url, form, Ct);
        }

        return await client.SendJsonAsync(new HttpMethod(entry.Method), url, body, Ct);
    }

    private static async Task<Actors> CreateActorsAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var signedIn = new Dictionary<MatrixActor, (HttpClient, Guid)>();
        foreach (var (actor, roles) in new[]
        {
            (MatrixActor.User, Array.Empty<string>()),
            (MatrixActor.CommunityMember, []),
            (MatrixActor.CommunityAdminOwn, []),
            (MatrixActor.CommunityAdminOther, []),
            (MatrixActor.SystemAdmin, [Roles.Admin]),
            (MatrixActor.Developer, [Roles.Developer]),
            (MatrixActor.DeveloperAdmin, [Roles.Developer, Roles.Admin]),
            (MatrixActor.QuestionnaireAdmin, [Roles.QuestionnaireAdmin]),
        })
        {
            var (client, account) = await factory.SignedInClientAsync(actor.ToString().ToLowerInvariant(), ct, roles);
            signedIn[actor] = (client, account.Id);
        }

        var other = await factory.CreateCommunityAsync(ct, "Other");
        await factory.AddMembershipAsync(other.Id, signedIn[MatrixActor.CommunityAdminOther].Item2, CommunityRole.Admin, ct);
        return new Actors(signedIn, other.Id);
    }

    private Task<int> AuditCountAsync() => _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAuthorizationMatrixTests(SqliteApiFactory factory)
    : AuthorizationMatrixTests(factory), IClassFixture<SqliteApiFactory>
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AuthorizationMatrix.AllCases), MemberType = typeof(AuthorizationMatrix))]
    public Task Endpoint_ByRoleAndScope_AnswersAsTheMatrixSays(string endpoint, MatrixActor actor) =>
        EndpointAnswersAsTheMatrixSaysAsync(endpoint, actor);

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AuthorizationMatrix.MissingTargetCases), MemberType = typeof(AuthorizationMatrix))]
    public Task Endpoint_TargetDoesNotExist_404OnlyForACallerWithTheRight(string endpoint, MatrixActor actor) =>
        MissingTargetAnswersAsTheMatrixSaysAsync(endpoint, actor);
}

public sealed class PostgresAuthorizationMatrixTests(PostgresApiFactory factory)
    : AuthorizationMatrixTests(factory), IClassFixture<PostgresApiFactory>
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AuthorizationMatrix.SampleCases), MemberType = typeof(AuthorizationMatrix))]
    public Task Endpoint_ByRoleAndScope_AnswersAsTheMatrixSays(string endpoint, MatrixActor actor) =>
        EndpointAnswersAsTheMatrixSaysAsync(endpoint, actor);

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AuthorizationMatrix.SampleMissingTargetCases), MemberType = typeof(AuthorizationMatrix))]
    public Task Endpoint_TargetDoesNotExist_404OnlyForACallerWithTheRight(string endpoint, MatrixActor actor) =>
        MissingTargetAnswersAsTheMatrixSaysAsync(endpoint, actor);
}
