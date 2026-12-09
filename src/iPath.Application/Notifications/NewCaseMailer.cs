using iPath.Application.Abstractions;
using iPath.Application.Accounts;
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
// What a subject or body may hold: see NewCaseMail. Only the case's body site and case type reach the mail, and only the community setting decides whether.
//
// Invariant: `db` and the context behind `queue` are the same scoped AppDbContext (as for TaskMailer).
public sealed class NewCaseMailer(IMailQueue queue, IMailConfiguration mailConfiguration, AccountSettings account, IValueSetCatalog catalog, ILogger<NewCaseMailer> log)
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
        var siteTitles = new Dictionary<string, string?>();

        // Everything that can fail is done first; the mail rows are added in the last loop.
        var planned = new List<(string Address, NewCaseMail Model, string Language)>();
        foreach (var person in people)
        {
            if (sent.GetValueOrDefault(person.Email!) >= PerRecipientPerHour)
            {
                continue;
            }

            string? bodySite = null;
            string? material = null;
            var language = settings.MailLanguageOf(person.Id);
            if (withDetails)
            {
                bodySite = BodySiteText(@case.BodySiteCode, topography, language, siteTitles);
                material = CaseTypeNames.Material(@case.CaseType, language, group.CaseTypes);
            }

            planned.Add((person.Email!, new NewCaseMail(groupName, communityName, link, settingsLink, bodySite, material), language));
        }

        foreach (var (address, model, language) in planned)
        {
            // A refused address (it passed validation when it was saved) writes no mail; the bell row stays.
            _ = queue.Enqueue(address, model, language);
        }
    }

    // The code's title in the recipient's language, else the code itself when it is a topography code (no patient value); null for a case without one.
    private string? BodySiteText(string? code, string valueSet, string language, Dictionary<string, string?> cache)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var key = $"{language}|{code}";
        if (!cache.TryGetValue(key, out var text))
        {
            var title = catalog.Titles(valueSet, [code], language)?.GetValueOrDefault(code);
            text = MailSafeText.Clean(!string.IsNullOrWhiteSpace(title) ? title : Topography.Parse(code) is null ? null : code);
            cache[key] = text;
        }

        return text;
    }
}
