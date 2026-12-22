using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Application.Mail;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Application.Notifications;

// NOTIF2: one mail per new case to each person who gets the case's "new case" event by e-mail. NOTIF3: that is the e-mail channel, with its own source apart
// from the bell (RecipientSettings.GetsNewCaseMail: opt-in, the group's own choice else the profile default, both off unless switched on; the body-site and
// case-type filters are shared with the bell); the callers already restricted the people to those who can act and see the published case, not the person
// who published it. On top of that: not the case's
// owner (the author needs no mail about their own case), not a person whose daily summary for the group is on and who got the bell row (the summary counts the case instead),
// alerts not suspended, an address, and mail sending possible. The mails are queued in the handler's unit of work, as TaskMailer does, so a rolled-back
// publication sends nothing and the sender (the job worker) writes them off the request path.
//
// Like the task mails, and unlike the summary, a mail is NOT written while sending is paused or no sender is set up: no burst of stale "new case" mails
// when sending resumes. The bell row stays.
//
// Volume: a burst of cases is a burst of mails, but a person gets at most PerRecipientPerHour of these mails in an hour (the pattern of the account
// mails' hourly caps: the queued mail rows of the template and recipient are counted). The cases over the cap keep their bell row and are in the daily
// summary for those who use it.
//
// What a subject or body may hold: see NewCaseMail. NOTIF2: the case's body site and case type, while the community's "case details in mail subject" master is on.
// NOTIF4: also the case title ("case title in the subject", needs the master), and the case description (NewCaseContent) for a person who wants it
// (RecipientSettings.WantsCaseContent) while the community allows it ("case content in mails") AND the person is, right now, an effective member of the group, which is
// the rule that lets a person see a published case (ContentAccess.VisibleCases). The defaults of the three switches are MailContentDefaults.
//
// Invariant: `db` and the context behind `queue` are the same scoped AppDbContext (as for TaskMailer).
public sealed class NewCaseMailer(IMailQueue queue, IMailConfiguration mailConfiguration, AccountSettings account, IValueSetCatalog catalog, ILegacyHtmlSanitizer sanitizer, ILogger<NewCaseMailer> log)
{
    public const int PerRecipientPerHour = 30;

    // A mail is a side channel: whatever fails here never fails the publication (as AutoAssignment). Every read comes before the first mail row is added, so a
    // failure leaves nothing half done. The log line holds the exception type, the case id and the counts, never an address.
    internal async Task QueueAsync(
        IAppDbContext db, UserManager<User> users, RecipientSettings settings, Case @case, IReadOnlyCollection<Guid> recipients, IReadOnlySet<Guid> withBellRow, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await QueueCoreAsync(db, users, settings, @case, recipients, withBellRow, now, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError("New-case mails for case {CaseId} were not queued ({ExceptionType}); {Recipients} people were to be told, the bell rows stay", @case.Id, e.GetType().Name, recipients.Count);
        }
    }

    private async Task QueueCoreAsync(
        IAppDbContext db, UserManager<User> users, RecipientSettings settings, Case @case, IReadOnlyCollection<Guid> recipients, IReadOnlySet<Guid> withBellRow, DateTimeOffset now, CancellationToken ct)
    {
        // The daily summary replaces the per-case mail only for a case it counts, and it counts bell rows: a person with the summary on but no bell row for this
        // case (bell source off or filtered) would get neither, so they get the mail (NOTIF3, review S3).
        var candidates = recipients.Where(id => id != @case.OwnerId && !(settings.WantsDailySummary(id) && withBellRow.Contains(id))).ToList();
        if (candidates.Count == 0)
        {
            return;
        }

        // The rollout switch (system setting "Mail per new case", default on): off, no mail row is made at all. And, as for the task mails, none while
        // sending is paused or no sender is set up.
        var system = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        if (system is { MailPerNewCase: false } || system?.SendingPaused == true || await mailConfiguration.SourceAsync(ct) == MailSource.None)
        {
            return;
        }

        var people = await users.Users.AsNoTracking()
            .Where(User.CanActWhere)
            .Where(u => candidates.Contains(u.Id) && u.AlertsSuspendedOn == null && u.Email != null)
            .Select(u => new { u.Id, u.Email })
            .ToListAsync(ct);
        if (people.Count == 0)
        {
            return;
        }

        var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == @case.GroupId, ct);
        var community = group is null ? null : await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == group.CommunityId, ct);
        if (group is null || community is null)
        {
            return;
        }

        var addresses = people.Select(p => p.Email!).ToList();
        var since = now - TimeSpan.FromHours(1);
        var sent = await db.MailMessages.AsNoTracking()
            .Where(m => m.TemplateName == NewCaseMail.Name && m.CreatedOn > since && addresses.Contains(m.Recipient))
            .GroupBy(m => m.Recipient)
            .Select(g => new { Recipient = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Recipient, g => g.Count, ct);

        var groupName = MailSafeText.Clean(group.Name) ?? "iPath";
        var communityName = MailSafeText.Clean(community.Name) ?? groupName;
        var link = account.CaseLink(@case.Id);
        var settingsLink = new Uri(account.PublicBaseUrl, "my/notification-settings").ToString();
        var topography = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        var withDetails = community.CaseDetailsInMailSubject;
        var systemSettings = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var summaryTemplate = CaseSummaryTemplates.EffectiveSummary(systemSettings, community);
        var templateValues = new CaseTemplateValues(catalog);
        var summaryByLanguage = new Dictionary<string, string>();
        var title = withDetails ? MailSafeText.Clean(@case.Title, NewCaseSubject.TitleMaxLength) : null;
        var siteTitles = new Dictionary<string, string?>();
        var bodySiteCode = Topography.Parse(@case.BodySiteCode) is null ? null : @case.BodySiteCode!.Trim();

        // NOTIF4: who gets the description. The community allows it, the person wants it, and the person may see the case right now (an effective member of the group; the
        // case is published at this point). A person who fails any of the three gets the short mail. The case's forms and free text are read once, only when someone gets them.
        var viewers = new HashSet<Guid>();
        if (community.CaseContentInMails && @case.State == CaseState.Published)
        {
            var wanting = people.Where(p => settings.WantsCaseContent(p.Id)).Select(p => p.Id).ToList();
            if (wanting.Count > 0)
            {
                viewers = (await EffectiveMembers.Pairs(db).Where(p => p.GroupId == @case.GroupId && wanting.Contains(p.UserId)).Select(p => p.UserId).ToListAsync(ct)).ToHashSet();
            }
        }

        // The content is optional and must never cost the mail: whatever fails while it is read or built (a stored response that cannot be read, a sanitiser error), the people
        // get the short mail. The log line holds the case id and the exception type only.
        IReadOnlyList<CaseFormInput> forms = [];
        string? comment = null;
        var contents = new Dictionary<string, string?>();
        if (viewers.Count > 0)
        {
            try
            {
                forms = (await CaseResponseReader.ReadAsync(db, @case.Id, ct))
                    .Select(r => new CaseFormInput(r.QuestionnaireName, r.Questionnaire, r.Response, r.TextMode, r.Templates))
                    .ToList();
                comment = @case.Description is { Length: > 0 } text && @case.DescriptionFormat == DescriptionFormat.LegacyHtml ? sanitizer.ToText(text) : @case.Description;
                foreach (var language in people.Where(p => viewers.Contains(p.Id)).Select(p => settings.MailLanguageOf(p.Id)).Distinct())
                {
                    var siteName = BodySiteName(@case.BodySiteCode, topography, language, siteTitles);
                    contents[language] = NewCaseContent.Build(language, NewCaseSubject.Region(siteName, bodySiteCode), CaseTypeNames.Material(@case.CaseType, language, group.CaseTypes), forms, comment, withDetails);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError("The description of case {CaseId} could not be built ({ExceptionType}); the new-case mails go out without it", @case.Id, e.GetType().Name);
                viewers = [];
                contents.Clear();
            }
        }

        // Everything that can fail is done first; the mail rows are added in the last loop.
        var planned = new List<(string Address, NewCaseMail Model, string Language)>();
        foreach (var person in people)
        {
            if (sent.GetValueOrDefault(person.Email!) >= PerRecipientPerHour)
            {
                continue;
            }

            var language = settings.MailLanguageOf(person.Id);
            var wantsContent = viewers.Contains(person.Id);
            string? bodySite = null;
            string? siteCode = null;
            string? material = null;
            string? content = null;
            string? qualifiers = null;
            string? summary = null;
            if (withDetails)
            {
                if (!summaryByLanguage.TryGetValue(language, out summary))
                {
                    var fields = await templateValues.ForCaseAsync(@case, group, community, language, db, ct);
                    summary = CaseSummaryTemplates.RenderSummary(summaryTemplate, fields, CaseSummaryTemplates.MaxLength - CaseSummaryTemplates.Lead(language).Length - 1);
                    summaryByLanguage[language] = summary;
                }
            }

            if (withDetails || wantsContent)
            {
                var siteName = BodySiteName(@case.BodySiteCode, topography, language, siteTitles);
                var caseMaterial = CaseTypeNames.Material(@case.CaseType, language, group.CaseTypes);
                if (withDetails)
                {
                    bodySite = siteName;
                    siteCode = bodySiteCode;
                    material = caseMaterial;
                    qualifiers = @case.BodySiteQualifiers.Count == 0
                        ? null
                        : string.Join(" · ", @case.BodySiteQualifiers.Select(q => catalog.QualifierTitle(language, q.Axis, q.Code, q.System)));
                }

                if (wantsContent)
                {
                    contents.TryGetValue(language, out content);
                }
            }

            planned.Add((person.Email!, new NewCaseMail(groupName, communityName, link, settingsLink, bodySite, material, title, siteCode, content, qualifiers, summary), language));
        }

        foreach (var (address, model, language) in planned)
        {
            // A refused address (it passed validation when it was saved) writes no mail; the bell row stays.
            _ = queue.Enqueue(address, model, language);
        }
    }

    // The code's display text in the recipient's language, as the case page shows it (the code itself is added by the subject and the content, NewCaseSubject.Region);
    // null for a case without a body site or a code the value set does not know.
    private string? BodySiteName(string? code, string valueSet, string language, Dictionary<string, string?> cache)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var key = $"{language}|{code}";
        if (!cache.TryGetValue(key, out var text))
        {
            text = MailSafeText.Clean(catalog.Titles(valueSet, [code], language)?.GetValueOrDefault(code));
            cache[key] = text;
        }

        return text;
    }
}
