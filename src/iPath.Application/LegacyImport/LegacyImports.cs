using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Domain.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.LegacyImport;

public static class LegacyImportErrors
{
    public static readonly Error NotConfigured = Error.Conflict(
        "LegacyImport.NotConfigured",
        "The legacy database is not configured (ConnectionStrings:LegacyIPath in user secrets or the environment).");

    public static readonly Error GroupNotFound = Error.NotFound("LegacyImport.GroupNotFound", "The legacy group was not found.");

    public static readonly Error HomeCommunityNotDecided = Error.Conflict(
        "LegacyImport.HomeCommunityNotDecided",
        "Home community not decided for this group: it is linked to several communities and LegacyImport:HomeCommunityByGroup has no entry for it.");

    public static readonly Error DefaultCommunityNameTaken = Error.Conflict(
        "LegacyImport.DefaultCommunityNameTaken",
        "This group goes to the default community, and none is set; a community with the name LegacyImport:DefaultCommunityName exists but is not the default. Make it the default (PUT /api/admin/settings) or configure another name.");

    public static readonly Error AlreadyRunning =
        Error.Conflict("LegacyImport.AlreadyRunning", "An import of this group is queued or running.");

    public static readonly Error CommandLineRunUnfinished = Error.Conflict(
        "LegacyImport.CommandLineRunUnfinished",
        "An unfinished command-line run exists for this group: finish it with the same command or abandon it with abandon-legacy-run.");

    public static readonly Error RunNotFound = Error.NotFound("LegacyImport.RunNotFound", "The import run was not found.");

    public static readonly Error InvalidPage = Error.Validation("LegacyImport.InvalidPage", "PageSize", "Page must be at least 1 and page size between 1 and 100.");
}

public enum LegacyImportRunState
{
    Queued,
    Running,
    Succeeded,
    Failed,
}

// ImportedGroupId: the group in iPath from an earlier import, if any. HomeCommunityDecided: false when the import would
// be refused (several links, no mapping entry).
public sealed record LegacyGroupDto(
    int LegacyId,
    string Name,
    IReadOnlyList<LegacyCommunityRef> Communities,
    int CaseCount,
    int MemberCount,
    DateTimeOffset? LastActivity,
    Guid? ImportedGroupId,
    bool HomeCommunityDecided);

public sealed record LegacyImportRunDto(
    Guid Id,
    int LegacyGroupId,
    Guid? GroupId,
    string? GroupName,
    LegacyImportRunState State,
    LegacyImportPhase Phase,
    int Attempts,
    string? LastError,
    DateTimeOffset StartedOn,
    DateTimeOffset? FinishedOn);

public sealed record LegacyImportLogLineDto(DateTimeOffset At, string Text);

public sealed record LegacyImportReviewItemDto(LegacyReviewKind Kind, int LegacyId, int? ParentLegacyId, string? Title, int CaseCount, int ImageCount);

public sealed record LegacyImportRunDetailsDto(
    LegacyImportRunDto Run,
    IReadOnlyList<LegacyImportCount> Counts,
    IReadOnlyList<LegacyImportLogLineDto> Log,
    IReadOnlyList<LegacyImportReviewItemDto> Review);

internal static class LegacyImportAccess
{
    // Developer and Admin both (the brief): the import writes content of every group into iPath.
    public static Task<Result<Actor, Error>> AuthorizeAsync(IAuthorizer authorizer, CancellationToken ct) =>
        authorizer.AuthorizeAsync(Permission.ImportLegacyContent, null, ct);

    public static async Task<List<LegacyImportRunDto>> RunsAsync(IAppDbContext db, IQueryable<LegacyImportRun> runs, CancellationToken ct)
    {
        var rows = await runs
            .Select(r => new
            {
                Run = r,
                Job = db.LegacyGroupImportJobs.Where(j => j.RunId == r.Id).Select(j => new { j.Status, j.Attempts, j.LastError }).FirstOrDefault(),
                GroupName = db.Groups.Where(g => g.Id == r.GroupId).Select(g => g.Name).FirstOrDefault(),
            })
            .AsNoTracking()
            .ToListAsync(ct);
        return rows.Select(x => new LegacyImportRunDto(
                x.Run.Id,
                x.Run.LegacyGroupId,
                x.Run.GroupId,
                x.GroupName,
                StateOf(x.Run.FinishedOn, x.Run.Phase, x.Job?.Status),
                x.Run.Phase,
                x.Job?.Attempts ?? 0,
                x.Job?.LastError,
                x.Run.StartedOn,
                x.Run.FinishedOn))
            .ToList();
    }

    // The job row may be gone (the daily cleanup); a finished run then still says so. A run ended before its last phase was abandoned.
    private static LegacyImportRunState StateOf(DateTimeOffset? finishedOn, LegacyImportPhase phase, JobStatus? job) => (finishedOn, job) switch
    {
        ({ }, _) => phase == LegacyImportPhase.Done ? LegacyImportRunState.Succeeded : LegacyImportRunState.Failed,
        (null, JobStatus.Queued) => LegacyImportRunState.Queued,
        (null, JobStatus.Processing) => LegacyImportRunState.Running,
        _ => LegacyImportRunState.Failed,
    };
}

public sealed record ListLegacyGroups(string? Search, int Page = 1, int PageSize = 25) : IQuery<Result<PagedResult<LegacyGroupDto>, Error>>;

public static class ListLegacyGroupsHandler
{
    public static async Task<Result<PagedResult<LegacyGroupDto>, Error>> Handle(
        ListLegacyGroups query,
        IAuthorizer authorizer,
        ILegacyGroupDirectory directory,
        LegacyImportOptions options,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await LegacyImportAccess.AuthorizeAsync(authorizer, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > 100)
        {
            return LegacyImportErrors.InvalidPage;
        }

        if (!directory.IsConfigured)
        {
            return LegacyImportErrors.NotConfigured;
        }

        var (items, total) = await directory.ListGroupsAsync(query.Search, query.Page, query.PageSize, ct);
        var legacyIds = items.Select(i => (int?)i.LegacyId).ToList();
        var imported = await db.Groups.AsNoTracking()
            .Where(g => legacyIds.Contains(g.LegacyId))
            .ToDictionaryAsync(g => g.LegacyId!.Value, g => g.Id, ct);
        return new PagedResult<LegacyGroupDto>(
            items.Select(i => new LegacyGroupDto(
                    i.LegacyId,
                    i.Name,
                    i.Communities,
                    i.CaseCount,
                    i.MemberCount,
                    i.LastActivity,
                    imported.TryGetValue(i.LegacyId, out var id) ? id : null,
                    LegacyHomeCommunity.Decide(i.LegacyId, i.Communities.Select(c => c.LegacyId).ToList(), options).Kind != HomeCommunityKind.Undecided))
                .ToList(),
            query.Page,
            query.PageSize,
            total);
    }
}

// Queues one import of a legacy group: a run row and its job, in one transaction.
public sealed record StartLegacyGroupImport(int LegacyGroupId);

public static class StartLegacyGroupImportHandler
{
    public static async Task<Result<LegacyImportRunDto, Error>> Handle(
        StartLegacyGroupImport command,
        IAuthorizer authorizer,
        ILegacyGroupDirectory directory,
        LegacyImportOptions options,
        IAppDbContext db,
        ILegacyImportQueue queue,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await LegacyImportAccess.AuthorizeAsync(authorizer, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!directory.IsConfigured)
        {
            return LegacyImportErrors.NotConfigured;
        }

        var group = await directory.FindGroupAsync(command.LegacyGroupId, ct);
        if (group is null)
        {
            return LegacyImportErrors.GroupNotFound;
        }

        var home = LegacyHomeCommunity.Decide(group.LegacyId, group.Communities.Select(c => c.LegacyId).ToList(), options);
        if (home.Kind == HomeCommunityKind.Undecided)
        {
            return LegacyImportErrors.HomeCommunityNotDecided;
        }

        if (home.Kind == HomeCommunityKind.SystemDefault && await DefaultCommunityNameTakenAsync(db, options, ct))
        {
            return LegacyImportErrors.DefaultCommunityNameTaken;
        }

        var unfinished = db.LegacyImportRuns.Where(r => r.LegacyGroupId == group.LegacyId && r.FinishedOn == null);
        if (await unfinished.AnyAsync(r => db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id && (j.Status == JobStatus.Queued || j.Status == JobStatus.Processing)), ct))
        {
            return LegacyImportErrors.AlreadyRunning;
        }

        if (await unfinished.AnyAsync(r => r.StartedBy == Guid.Empty && !db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id), ct))
        {
            return LegacyImportErrors.CommandLineRunUnfinished;
        }

        var now = clock.UtcNow;
        var run = LegacyImportRun.Start(Guid.CreateVersion7(now), group.LegacyId, actor.Value.UserId, now);
        db.LegacyImportRuns.Add(run);
        queue.Enqueue(run);
        return new LegacyImportRunDto(run.Id, run.LegacyGroupId, null, null, LegacyImportRunState.Queued, run.Phase, 0, null, now, null);
    }

    // The import would create the default community, but one with its name exists and is not the default: it is never
    // adopted by name (P1b fix round, decision 10). The job checks the same again.
    private static async Task<bool> DefaultCommunityNameTakenAsync(IAppDbContext db, LegacyImportOptions options, CancellationToken ct)
    {
        var defaultId = await db.SystemSettings.Select(s => s.DefaultCommunityId).SingleOrDefaultAsync(ct);
        if (defaultId is { } id && await db.Communities.AnyAsync(c => c.Id == id, ct))
        {
            return false;
        }

        var normalized = Community.Normalize(options.DefaultCommunityName);
        return await db.Communities.AnyAsync(c => c.NormalizedName == normalized, ct);
    }
}

public sealed record ListLegacyImportRuns(int Page = 1, int PageSize = 25) : IQuery<Result<PagedResult<LegacyImportRunDto>, Error>>;

public static class ListLegacyImportRunsHandler
{
    public static async Task<Result<PagedResult<LegacyImportRunDto>, Error>> Handle(
        ListLegacyImportRuns query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await LegacyImportAccess.AuthorizeAsync(authorizer, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > 100)
        {
            return LegacyImportErrors.InvalidPage;
        }

        var total = await db.LegacyImportRuns.CountAsync(ct);
        var page = db.LegacyImportRuns
            .OrderByDescending(r => r.StartedOn)
            .ThenByDescending(r => r.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize);
        return new PagedResult<LegacyImportRunDto>(await LegacyImportAccess.RunsAsync(db, page, ct), query.Page, query.PageSize, total);
    }
}

// The newest LogLimit lines, oldest first.
public sealed record GetLegacyImportRun(Guid RunId) : IQuery<Result<LegacyImportRunDetailsDto, Error>>
{
    public const int LogLimit = 500;
}

public static class GetLegacyImportRunHandler
{
    public static async Task<Result<LegacyImportRunDetailsDto, Error>> Handle(
        GetLegacyImportRun query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await LegacyImportAccess.AuthorizeAsync(authorizer, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var run = (await LegacyImportAccess.RunsAsync(db, db.LegacyImportRuns.Where(r => r.Id == query.RunId), ct)).SingleOrDefault();
        if (run is null)
        {
            return LegacyImportErrors.RunNotFound;
        }

        var counts = (await db.LegacyImportRuns.AsNoTracking().SingleAsync(r => r.Id == query.RunId, ct)).Counts();
        var log = await db.LegacyImportLogLines
            .Where(l => l.RunId == query.RunId)
            .OrderByDescending(l => l.At)
            .ThenByDescending(l => l.Id)
            .Take(GetLegacyImportRun.LogLimit)
            .Select(l => new LegacyImportLogLineDto(l.At, l.Text))
            .ToListAsync(ct);
        log.Reverse();
        var review = await db.LegacyImportReviewItems
            .Where(i => i.RunId == query.RunId)
            .OrderBy(i => i.Kind)
            .ThenBy(i => i.LegacyId)
            .Select(i => new LegacyImportReviewItemDto(i.Kind, i.LegacyId, i.ParentLegacyId, i.Title, i.CaseCount, i.ImageCount))
            .ToListAsync(ct);
        return new LegacyImportRunDetailsDto(run, counts, log, review);
    }
}
