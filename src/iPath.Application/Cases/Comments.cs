using iPath.Application.TaskAssignments;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Authorization;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Application.Live;
using iPath.Application.Notifications;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// "Comments:GraceTime" (D1): how long authors may edit their own comments, unless the community overrides it
// (Community.CommentGraceMinutes). In a blind case the end of the grace time also locks an opinion.
public sealed record CommentSettings(TimeSpan GraceTime)
{
    public const string GraceTimeKey = "Comments:GraceTime";
    public static readonly TimeSpan DefaultGraceTime = TimeSpan.FromMinutes(15);

    public TimeSpan For(int? communityOverrideMinutes) =>
        communityOverrideMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : GraceTime;
}

// What the caller may do with one comment (D1). Its author edits it while it is not locked (the grace time, or until
// "Lock my opinion"); after that only the case's managers (the group's moderators, the home community's admins, the
// system admin) do. Lock: the author's, in a blind case, while the opinion is not locked. EditableUntil: the end of
// the author's grace time while that is what allows the edit; null otherwise.
// K1a: Delete is its own rule (a manager deletes before or after the lock, unlike the edit): a manager of the case at any
// time, the author before their lock; never a tombstone, never on a case that is not published.
// CGRACE1: PublishAt: the comment is still a draft (only its author sees it) and is published at this time, when the grace time ends; null once published.
public sealed record CommentRights(bool Edit, bool Lock, DateTimeOffset? EditableUntil, bool Delete = false, DateTimeOffset? PublishAt = null)
{
    public static CommentRights For(Comment comment, Guid viewerId, bool manages, bool blind, bool published, DateTimeOffset now)
    {
        if (comment.IsRemoved)
        {
            return new CommentRights(false, false, null);
        }

        var locked = comment.IsLocked(now);
        var own = comment.AuthorId == viewerId;
        var byAuthor = own && !locked && published;
        var byManager = manages && locked && published;
        return new CommentRights(byAuthor || byManager, own && blind && !locked && published, byAuthor ? comment.EditableUntil : null, published && (manages || (own && !locked)),
            comment.IsDraft(now) ? comment.EditableUntil : null);
    }
}

internal static class CommentViews
{
    public static CommentDto Dto(Comment comment, PersonDto author, Guid viewerId, bool manages, bool blind, bool published, DateTimeOffset now, CommentResponse? response = null) =>
        CommentDto.From(comment, author, comment.IsLocked(now), CommentRights.For(comment, viewerId, manages, blind, published, now), comment.IsRemoved ? null : CommentForms.Dto(response));

    // The case the caller sees, with what decides the comment rules.
    public static Task<CommentScene?> SceneAsync(IAppDbContext db, Actor actor, Guid caseId, CancellationToken ct) =>
        ContentAccess.VisibleCases(db, actor)
            .Where(c => c.Id == caseId)
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => new { Case = c, g.CommunityId })
            .Join(db.Communities, x => x.CommunityId, m => m.Id, (x, m) => new CommentScene(x.Case, m.CommentGraceMinutes, m.Id))
            .SingleOrDefaultAsync(ct);

    // A comment the caller may not see answers like one that does not exist, on edit and lock alike. A manager also
    // reaches the others' locked opinions of a case once they revealed them there (D1 fix round, provisional for the maintainer:
    // their own audit entry of a reveal on this case); without one, a hidden opinion is 404 for them too, so its id
    // cannot be probed.
    public static async Task<Comment?> FindAsync(IAppDbContext db, Actor actor, Case @case, Guid commentId, bool manages, DateTimeOffset now, CancellationToken ct)
    {
        var comment = await db.Comments.SingleOrDefaultAsync(m => m.Id == commentId && m.CaseId == @case.Id, ct);
        if (comment is null)
        {
            return null;
        }

        if (await ContentAccess.VisibleComments(db, actor.UserId, now).AnyAsync(m => m.Id == comment.Id, ct))
        {
            return comment;
        }

        return manages && comment.IsPublished(now) && await RevealedAsync(db, actor, @case, ct) ? comment : null;
    }

    private static Task<bool> RevealedAsync(IAppDbContext db, Actor actor, Case @case, CancellationToken ct)
    {
        var caseId = @case.Id.ToString();
        var userId = actor.UserId.ToString();
        return db.AuditLog.AnyAsync(
            e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == caseId && e.Action == DomainEventMappings.HiddenOpinionsRevealedAction && e.UserId == userId,
            ct);
    }
}

internal sealed record CommentScene(Case Case, int? CommentGraceMinutes, Guid CommunityId);

// Anyone who sees a published case may comment (decision 21 §5: members comment). A case the caller may not see answers
// 404; one it sees that is not published, 409. With DocumentId the comment is on that document, which must belong to
// the case (404 otherwise). The grace time is the community's when the comment is posted (D1). K1a: Type (missing: Comment on
// the case, Note on a document); the order of the checks is rule table P: unknown or misplaced type 400, not entitled 403,
// not switched on 409, then the text. VIEW1: ViewRegion only on a comment on a Wsi (400 before the type rules); its thumbnail is
// decoded and re-encoded before anything is written.
public sealed record PostComment(Guid CaseId, string? Text, Guid? DocumentId = null, string? Type = null, string? MorphologyCode = null, CommentFormInput? Form = null, Guid? Id = null, ViewRegion? ViewRegion = null);

public static class PostCommentHandler
{
    public static async Task<Result<CommentDto, Error>> Handle(
        PostComment command,
        IAuthorizer authorizer,
        UserManager<User> users,
        TaskMailer mailer,
        CommentMailer commentMailer,
        IAppDbContext db,
        CommentSettings settings,
        IValueSetCatalog catalog,
        IOperationClock clock,
        IViewThumbnails thumbnails,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (command.Id == Guid.Empty)
        {
            return CaseErrors.CommentIdInvalid;
        }

        var scene = await CommentViews.SceneAsync(db, actor.Value, command.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        // A client-chosen id (the phone's outbox retries over a bad line): the same id again answers the existing comment, but only to its author on this
        // case. Every other match answers as an unknown comment does, never with the comment, but only where the comment would be inserted, after the rules.
        var foreignId = false;
        if (command.Id is { } chosen && await db.Comments.SingleOrDefaultAsync(m => m.Id == chosen, ct) is { } existing)
        {
            foreignId = existing.CaseId != scene.Case.Id || existing.AuthorId != actor.Value.UserId;
            if (!foreignId)
            {
                var storedForm = await db.CommentResponses.AsNoTracking().SingleOrDefaultAsync(r => r.CommentId == existing.Id, ct);
                var owner = await People.LoadAsync(users, db, [existing.AuthorId], ct);
                var canManage = await ContentAccess.ManagesAsync(db, actor.Value, scene.Case, ct);
                return CommentViews.Dto(existing, People.Of(owner, existing.AuthorId), actor.Value.UserId, canManage, scene.Case.CommentsHiddenUntilOwnComment, scene.Case.State == CaseState.Published, clock.UtcNow, storedForm);
            }
        }

        if (scene.Case.State != CaseState.Published)
        {
            return CaseErrors.NotPublished;
        }

        CaseDocumentKind? documentKind = null;
        if (command.DocumentId is { } documentId)
        {
            documentKind = await db.CaseDocuments.AsNoTracking()
                .Where(d => d.Id == documentId && d.CaseId == command.CaseId)
                .Select(d => (CaseDocumentKind?)d.Kind)
                .SingleOrDefaultAsync(ct);
            if (documentKind is null)
            {
                return CaseErrors.DocumentNotFound;
            }
        }

        ViewRegion? view = null;
        if (command.ViewRegion is { } asked)
        {
            var region = ViewRegion.Create(asked.X, asked.Y, asked.Width, asked.Height, asked.Thumbnail);
            if (region.IsFailure)
            {
                return region.Error;
            }

            view = region.Value;
            var placed = Comment.CheckView(view, command.DocumentId, documentKind);
            if (placed.IsFailure)
            {
                return placed.Error;
            }
        }

        var type = Comment.DefaultType(command.DocumentId);
        if (command.Type is not null)
        {
            var parsed = CommentTypeSettings.Parse(command.Type);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            type = parsed.Value;
        }

        if ((type == CommentType.Note) != (command.DocumentId is not null))
        {
            return CaseErrors.CommentTypeNotAllowedHere;
        }

        if (!await CommentTypes.MayWriteAsync(db, actor.Value, scene.Case, scene.CommunityId, type, ct))
        {
            return AccessRules.Forbidden;
        }

        if (type != CommentType.Note && !(await CommentTypes.ActiveAsync(db, scene.Case.GroupId, ct)).Contains(type))
        {
            return CaseErrors.CommentTypeNotActive;
        }

        var code = await CommentTypes.CheckCodeAsync(db, catalog, scene.Case.GroupId, type, command.MorphologyCode, ct);
        if (code.IsFailure)
        {
            return code.Error;
        }

        (Guid QuestionnaireId, Guid VersionId, string Json)? form = null;
        if (command.Form is not null)
        {
            var checkedForm = await CommentForms.CheckNewAsync(db, scene.Case, type, command.Form, ct);
            if (checkedForm.IsFailure)
            {
                return checkedForm.Error;
            }

            form = checkedForm.Value;

            if (string.IsNullOrWhiteSpace(command.Text) && !QuestionnaireResponse.HasAnswers(checkedForm.Value.Json))
            {
                return CaseErrors.CommentRequired;
            }
        }

        if (foreignId)
        {
            return CaseErrors.CommentNotFound;
        }

        // The picture is decoded here, before anything is written; only the re-encoded bytes are kept.
        if (view?.Thumbnail is { } picture)
        {
            var normalized = await thumbnails.NormalizeAsync(picture, ct);
            if (normalized is null)
            {
                return CaseErrors.ViewThumbnailInvalid;
            }

            view = view with { Thumbnail = normalized };
        }

        var now = clock.UtcNow;
        var posted = Comment.Post(
            command.Id ?? Guid.CreateVersion7(now), command.CaseId, command.DocumentId, actor.Value.UserId, command.Text, now, settings.For(scene.CommentGraceMinutes), type, code.Value, hasForm: form is not null,
            view: view, documentKind: documentKind);
        if (posted.IsFailure)
        {
            return posted.Error;
        }

        db.Comments.Add(posted.Value);
        CommentResponse? response = null;
        if (form is { } answers)
        {
            response = CommentResponse.Create(Guid.CreateVersion7(now), posted.Value.Id, answers.QuestionnaireId, answers.VersionId, answers.Json);
            db.CommentResponses.Add(response);
        }

        // CGRACE1: a new comment is a draft (only its author sees it) until its grace time is over; then CommentPublication (the job) tells the others and completes
        // the task. A community that sets the grace time to 0 publishes at once, here.
        if (!posted.Value.IsDraft(now))
        {
            await CommentPublication.PublishAsync(db, users, mailer, commentMailer, scene.Case, posted.Value, now, ct);
        }

        var people = await People.LoadAsync(users, db, [actor.Value.UserId], ct);
        var manages = await ContentAccess.ManagesAsync(db, actor.Value, scene.Case, ct);
        return CommentViews.Dto(posted.Value, People.Of(people, actor.Value.UserId), actor.Value.UserId, manages, scene.Case.CommentsHiddenUntilOwnComment, true, now, response);
    }
}

// D1: the author within the grace time, a manager after it (CommentRights). A comment the caller may not see: 404. The
// author after the grace time (or after locking): 409 Comment.Locked; anyone else without the right: 403.
public sealed record EditComment(Guid CaseId, Guid CommentId, string? Text, string? MorphologyCode = null, string? Response = null);

public static class EditCommentHandler
{
    public static async Task<Result<CommentDto, Error>> Handle(
        EditComment command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IValueSetCatalog catalog,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var scene = await CommentViews.SceneAsync(db, actor.Value, command.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        var now = clock.UtcNow;
        var @case = scene.Case;
        // TOKEN2: the scope comments:write is for the subject's own comments; an API token never uses a moderator's power over another's.
        var manages = currentUser.ApiTokenId is null && await ContentAccess.ManagesAsync(db, actor.Value, @case, ct);
        var comment = await CommentViews.FindAsync(db, actor.Value, @case, command.CommentId, manages, now, ct);
        if (comment is null)
        {
            return CaseErrors.CommentNotFound;
        }

        if (@case.State != CaseState.Published)
        {
            return CaseErrors.NotPublished;
        }

        if (comment.IsRemoved)
        {
            return CaseErrors.CommentRemoved;
        }

        var blind = @case.CommentsHiddenUntilOwnComment;
        var rights = CommentRights.For(comment, actor.Value.UserId, manages, blind, published: true, now);
        if (!rights.Edit)
        {
            return comment.AuthorId == actor.Value.UserId ? CaseErrors.CommentLocked : AccessRules.Forbidden;
        }

        string? code = null;
        if (command.MorphologyCode is { } raw && (Morphology.Parse(raw) ?? raw.Trim()) is var requested && requested != comment.MorphologyCode)
        {
            var checkedCode = await CommentTypes.CheckCodeAsync(db, catalog, @case.GroupId, comment.Type, requested, ct);
            if (checkedCode.IsFailure)
            {
                return checkedCode.Error;
            }

            code = checkedCode.Value ?? string.Empty;
        }

        var existing = await db.CommentResponses.SingleOrDefaultAsync(r => r.CommentId == comment.Id, ct);
        string? answers = null;
        if (command.Response is not null)
        {
            if (existing is null)
            {
                return CaseErrors.ResponseNotTheCommentForm;
            }

            var json = QuestionnaireResponse.Validate(command.Response, CommentResponse.MaxBytes);
            if (json.IsFailure)
            {
                return json.Error;
            }

            answers = json.Value;
        }

        var answersChanged = answers is not null && answers != existing!.Json;
        var resultingText = command.Text ?? (existing is not null ? comment.Text : null);
        if (existing is not null && string.IsNullOrWhiteSpace(resultingText) && !QuestionnaireResponse.HasAnswers(answers ?? existing.Json))
        {
            return CaseErrors.CommentRequired;
        }

        var edited = comment.Edit(command.Text, now, code, answersChanged, hasForm: existing is not null);
        if (edited.IsFailure)
        {
            return edited.Error;
        }

        if (answersChanged)
        {
            existing!.Replace(answers!);
        }

        var people = await People.LoadAsync(users, db, [comment.AuthorId], ct);
        return CommentViews.Dto(comment, People.Of(people, comment.AuthorId), actor.Value.UserId, manages, blind, true, now, existing);
    }
}

// CGRACE1: the publication of a comment whose grace time is over, for the job (CommentPublicationJob in Infrastructure; the rules are here with the other
// comment rules). Visibility is not the job's: a comment is visible to everybody from EditableUntil on (ContentAccess.NotDrafts, derived from the clock), the
// job does what is done once at publication: the notification, the task completion, the live signal, the marker. Due: not removed (a deleted draft never
// does any of it), not marked yet, EditableUntil passed. An edit does not move EditableUntil, so it does not move the publication either. The bell rows are
// those of OnCommentAsync (same recipients and rules, checked now: a blind case, a banned owner, a person who no longer sees the case tell nobody), saved with
// the marker; the marker is a concurrency token, so of two writers (a second run, the author's lock) one fails and nobody is told twice.
public static class CommentPublication
{
    public static Task<List<Guid>> DueAsync(IAppDbContext db, DateTimeOffset now, int max, CancellationToken ct) =>
        db.Comments.AsNoTracking()
            .Where(c => c.NotifiedOn == null && c.RemovedOn == null && c.EditableUntil <= now)
            .OrderBy(c => c.EditableUntil)
            .ThenBy(c => c.Id)
            .Select(c => c.Id)
            .Take(max)
            .ToListAsync(ct);

    // False: nothing to do (published already, removed or not due any more); the caller saves after a true.
    public static async Task<bool> RunAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, CommentMailer commentMailer, Guid commentId, DateTimeOffset now, CancellationToken ct)
    {
        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == commentId && c.NotifiedOn == null && c.RemovedOn == null && c.EditableUntil <= now, ct);
        if (comment is null)
        {
            return false;
        }

        var @case = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == comment.CaseId, ct);
        if (@case is not null)
        {
            await PublishAsync(db, users, mailer, commentMailer, @case, comment, now, ct);
        }
        else
        {
            comment.MarkNotified(now);
        }

        return true;
    }

    // What publication does, once, in the caller's save: the bell rows and (NOTIF5) the comment mails (OnCommentAsync), the completion of the author's task by a FinalAssessment or a
    // FollowUp (TaskCompletion: a state change, so it waits for the publication too: a draft that is deleted must not complete a task), the live signal to the
    // readers (the author is the actor and gets none: the page refreshes the comment from its PublishAt), and the marker.
    internal static async Task PublishAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, CommentMailer commentMailer, Case @case, Comment comment, DateTimeOffset now, CancellationToken ct)
    {
        await CaseNotifications.OnCommentAsync(db, users, commentMailer, @case, comment, now, ct);
        await TaskCompletion.OnCommentAsync(db, users, mailer, @case, comment.AuthorId, comment.Type, now, ct);
        db.RaiseLive(LiveEvent.CommentPosted(@case.GroupId, @case.Id, comment.Id, comment.AuthorId, now));
        comment.MarkNotified(now);
    }
}

// K1a: removes a comment and leaves a tombstone (rule table D): no text, no notification, an audit entry without text. In this
// order: the comment visible to the caller (404), the case published (409), already removed (409 Comment.Removed), then the
// rights (the author after their lock 409 Comment.Locked, anyone else without the right 403).
public sealed record DeleteComment(Guid CaseId, Guid CommentId);

public static class DeleteCommentHandler
{
    public static async Task<Result<CommentDto, Error>> Handle(
        DeleteComment command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var scene = await CommentViews.SceneAsync(db, actor.Value, command.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        var now = clock.UtcNow;
        var @case = scene.Case;
        // TOKEN2: the scope comments:write is for the subject's own comments; an API token never uses a moderator's power over another's.
        var manages = currentUser.ApiTokenId is null && await ContentAccess.ManagesAsync(db, actor.Value, @case, ct);
        var comment = await CommentViews.FindAsync(db, actor.Value, @case, command.CommentId, manages, now, ct);
        if (comment is null)
        {
            return CaseErrors.CommentNotFound;
        }

        if (@case.State != CaseState.Published)
        {
            return CaseErrors.NotPublished;
        }

        if (comment.IsRemoved)
        {
            return CaseErrors.CommentRemoved;
        }

        var blind = @case.CommentsHiddenUntilOwnComment;
        var rights = CommentRights.For(comment, actor.Value.UserId, manages, blind, published: true, now);
        var own = comment.AuthorId == actor.Value.UserId;
        if (!rights.Delete)
        {
            return own ? CaseErrors.CommentLocked : AccessRules.Forbidden;
        }

        var removed = comment.Remove(own && !comment.IsLocked(now) ? CommentRemover.Author : CommentRemover.Manager, now);
        if (removed.IsFailure)
        {
            return removed.Error;
        }

        db.CommentResponses.RemoveRange(await db.CommentResponses.Where(r => r.CommentId == comment.Id).ToListAsync(ct));

        var people = await People.LoadAsync(users, db, [comment.AuthorId], ct);
        return CommentViews.Dto(comment, People.Of(people, comment.AuthorId), actor.Value.UserId, manages, blind, true, now);
    }
}

// D1: "Lock my opinion": the author, in a blind case, before the grace time ends. From then on the opinion counts: its
// author sees the others' locked opinions, and the others with a locked opinion see it.
public sealed record LockComment(Guid CaseId, Guid CommentId);

public static class LockCommentHandler
{
    public static async Task<Result<CommentDto, Error>> Handle(
        LockComment command,
        IAuthorizer authorizer,
        UserManager<User> users,
        TaskMailer mailer,
        CommentMailer commentMailer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var scene = await CommentViews.SceneAsync(db, actor.Value, command.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        var now = clock.UtcNow;
        var @case = scene.Case;
        var manages = await ContentAccess.ManagesAsync(db, actor.Value, @case, ct);
        var comment = await CommentViews.FindAsync(db, actor.Value, @case, command.CommentId, manages, now, ct);
        if (comment is null)
        {
            return CaseErrors.CommentNotFound;
        }

        if (comment.AuthorId != actor.Value.UserId)
        {
            return AccessRules.Forbidden;
        }

        if (@case.State != CaseState.Published)
        {
            return CaseErrors.NotPublished;
        }

        if (comment.IsRemoved)
        {
            return CaseErrors.CommentRemoved;
        }

        if (!@case.CommentsHiddenUntilOwnComment)
        {
            return CaseErrors.CommentNotAnOpinion;
        }

        var locked = comment.Lock(now);
        if (locked.IsFailure)
        {
            return locked.Error;
        }

        // CGRACE1: the lock ends the grace time, so the opinion is published now (nobody is told in a blind case; a task is completed).
        await CommentPublication.PublishAsync(db, users, mailer, commentMailer, @case, comment, now, ct);

        var people = await People.LoadAsync(users, db, [comment.AuthorId], ct);
        var response = await db.CommentResponses.AsNoTracking().SingleOrDefaultAsync(r => r.CommentId == comment.Id, ct);
        return CommentViews.Dto(comment, People.Of(people, comment.AuthorId), actor.Value.UserId, manages, true, true, now, response);
    }
}

// D1: "Show hidden opinions": a manager of the case (moderator, community admin, system admin) gets the others' locked
// opinions of a blind case for this request, next to the comments they see anyway. Every call writes an audit entry.
// Unlocked opinions of others stay hidden here too.
public sealed record RevealHiddenOpinions(Guid CaseId);

public sealed record RevealedOpinionsDto(IReadOnlyList<CommentDto> Comments, IReadOnlyList<CommentFormVersionDto>? CommentForms = null);

public static class RevealHiddenOpinionsHandler
{
    public static async Task<Result<RevealedOpinionsDto, Error>> Handle(
        RevealHiddenOpinions command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var @case = await ContentAccess.VisibleCases(db, actor.Value).SingleOrDefaultAsync(c => c.Id == command.CaseId, ct);
        if (@case is null)
        {
            return CaseErrors.NotFound;
        }

        if (!await ContentAccess.ManagesAsync(db, actor.Value, @case, ct))
        {
            return AccessRules.Forbidden;
        }

        if (!@case.CommentsHiddenUntilOwnComment)
        {
            return CaseErrors.NotBlind;
        }

        var now = clock.UtcNow;
        var viewerId = actor.Value.UserId;
        var comments = await ContentAccess.NotDrafts(db.Comments, viewerId, now).AsNoTracking()
            .Where(m => m.CaseId == @case.Id)
            .OrderBy(m => m.PostedOn)
            .ThenBy(m => m.Id)
            .ToListAsync(ct);
        @case.RecordHiddenOpinionsRevealed(comments.Count(m => m.AuthorId != viewerId && !m.IsRemoved), now);
        var people = await People.LoadAsync(users, db, comments.Select(m => m.AuthorId).Distinct().ToList(), ct);
        var published = @case.State == CaseState.Published;
        var responses = await CommentForms.OfAsync(db, comments.Where(m => !m.IsRemoved).Select(m => m.Id).ToList(), ct);
        return new RevealedOpinionsDto(
            comments
                .Select(m => CommentViews.Dto(m, People.Of(people, m.AuthorId), viewerId, true, true, published, now, responses.GetValueOrDefault(m.Id)))
                .ToList(),
            await CommentForms.VersionsAsync(db, @case.GroupId, responses.Values, ct));
    }
}
