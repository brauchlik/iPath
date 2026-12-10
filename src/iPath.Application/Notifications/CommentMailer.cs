using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Application.Mail;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Application.Notifications;

// NOTIF5: one mail per published comment to each person who gets the comment event by e-mail ("a new comment on any case of this group", "a new comment on my case";
// RecipientSettings.GetsCommentMail, opt-in per group, no profile default). The caller (CaseNotifications.OnCommentAsync) found the people by the rules of the bell rows:
// who may see the case, effective member, the body-site filter, never the author, nobody in a blind case, nothing while the comment is a draft (it runs at publication,
// CommentPublication). On top of that, as NewCaseMailer: not a person whose daily summary for the group is on and who got the bell row, alerts not suspended, an address,
// sending not paused and a sender set up, at most PerRecipientPerHour of these mails per person in an hour. The rollout switch "Mail per new case" does not apply. The mails are
// queued in the caller's unit of work, so a rolled-back publication sends nothing.
//
// What a subject or body may hold: see NewCommentMail. The comment's text only while the community allows case content, the person wants it (the same per-person switch as the
// case description, RecipientSettings.WantsCaseContent) and the person is right now an effective member of the group and the case is published (ContentAccess.VisibleCases).
//
// Invariant: `db` and the context behind `queue` are the same scoped AppDbContext (as for NewCaseMailer).
public sealed class CommentMailer(IMailQueue queue, IMailConfiguration mailConfiguration, AccountSettings account, IValueSetCatalog catalog, ILogger<CommentMailer> log)
{
    public const int PerRecipientPerHour = NewCaseMailer.PerRecipientPerHour;

    // A mail is a side channel: whatever fails here never fails the publication. Every read comes before the first mail row is added. The log line holds the exception type,
    // the case id and the counts, never an address or a text.
    // ownerSeesCase: the caller's check that the case's owner may be told (can act, not banned, sees the case).
    internal async Task QueueAsync(
        IAppDbContext db,
        UserManager<User> users,
        RecipientSettings settings,
        Case @case,
        Comment comment,
        IReadOnlyCollection<Guid> recipients,
        IReadOnlySet<Guid> withBellRow,
        bool ownerSeesCase,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (recipients.Count == 0)
        {
            return;
        }

        try
        {
            await QueueCoreAsync(db, users, settings, @case, comment, recipients, withBellRow, ownerSeesCase, now, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError("Comment mails for case {CaseId} were not queued ({ExceptionType}); {Recipients} people were to be told, the bell rows stay", @case.Id, e.GetType().Name, recipients.Count);
        }
    }

    private async Task QueueCoreAsync(
        IAppDbContext db,
        UserManager<User> users,
        RecipientSettings settings,
        Case @case,
        Comment comment,
        IReadOnlyCollection<Guid> recipients,
        IReadOnlySet<Guid> withBellRow,
        bool ownerSeesCase,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // The daily summary replaces the mail only for an event it counts, and it counts bell rows (the NewCaseMailer rule).
        var candidates = recipients.Where(id => id != comment.AuthorId && !(settings.WantsDailySummary(id) && withBellRow.Contains(id))).Distinct().ToList();
        if (candidates.Count == 0)
        {
            return;
        }

        var system = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        if (system?.SendingPaused == true || await mailConfiguration.SourceAsync(ct) == MailSource.None)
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
            .Where(m => m.TemplateName == NewCommentMail.Name && m.CreatedOn > since && addresses.Contains(m.Recipient))
            .GroupBy(m => m.Recipient)
            .Select(g => new { Recipient = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Recipient, g => g.Count, ct);

        // Who sees the case right now: the owner when the caller checked it, an effective member while the case is published. Only they are told who commented (the bell row
        // names the commenter only to a reader who sees the case), and only they can get the comment's text.
        var ids = people.Select(p => p.Id).ToList();
        var members = @case.State == CaseState.Published
            ? (await EffectiveMembers.Pairs(db).Where(p => p.GroupId == @case.GroupId && ids.Contains(p.UserId)).Select(p => p.UserId).ToListAsync(ct)).ToHashSet()
            : [];
        bool Sees(Guid id) => members.Contains(id) || (ownerSeesCase && id == @case.OwnerId);

        var authors = await People.LoadAsync(users, db, [comment.AuthorId], ct);
        var authorName = MailSafeText.Clean(authors.GetValueOrDefault(comment.AuthorId)?.UserName);
        var text = community.CaseContentInMails ? NewCommentText.Of(comment.Text) : null;

        var groupName = MailSafeText.Clean(group.Name) ?? "iPath";
        var communityName = MailSafeText.Clean(community.Name) ?? groupName;
        var link = account.CaseLink(@case.Id);
        var settingsLink = new Uri(account.PublicBaseUrl, "my/notification-settings").ToString();
        var topography = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        var withDetails = community.CaseDetailsInMailSubject;
        var title = withDetails && community.CaseTitleInMailSubject ? MailSafeText.Clean(@case.Title, NewCaseSubject.TitleMaxLength) : null;
        var bodySiteCode = Topography.Parse(@case.BodySiteCode) is null ? null : @case.BodySiteCode!.Trim();
        var siteTitles = new Dictionary<string, string?>();

        var planned = new List<(string Address, NewCommentMail Model, string Language)>();
        foreach (var person in people)
        {
            if (sent.GetValueOrDefault(person.Email!) >= PerRecipientPerHour)
            {
                continue;
            }

            var language = settings.MailLanguageOf(person.Id);
            var sees = Sees(person.Id);
            var withText = text is not null && members.Contains(person.Id) && settings.WantsCaseContent(person.Id);
            string? bodySite = null;
            string? material = null;
            if (withDetails)
            {
                bodySite = BodySiteName(@case.BodySiteCode, topography, language, siteTitles);
                material = CaseTypeNames.Material(@case.CaseType, language, group.CaseTypes);
            }

            planned.Add((person.Email!, new NewCommentMail(groupName, communityName, link, settingsLink, sees ? authorName : null, bodySite, material, title, withDetails ? bodySiteCode : null, withText ? text : null), language));
        }

        foreach (var (address, model, language) in planned)
        {
            // A refused address writes no mail; the bell row stays.
            _ = queue.Enqueue(address, model, language);
        }
    }

    private string? BodySiteName(string? code, string valueSet, string language, Dictionary<string, string?> cache)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var key = $"{language}|{code}";
        if (!cache.TryGetValue(key, out var name))
        {
            name = MailSafeText.Clean(catalog.Titles(valueSet, [code], language)?.GetValueOrDefault(code));
            cache[key] = name;
        }

        return name;
    }
}
