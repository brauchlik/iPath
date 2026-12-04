using System.Globalization;
using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Files;
using iPath.Application.Jobs;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.LegacyImport;

// Test seams. BeforeSave: awaited inside a batch's transaction, after its work and before it is saved. AfterBatch:
// awaited after every committed batch. Both with the phase the batch belonged to.
public sealed class LegacyImportHooks
{
    public Func<LegacyImportPhase, CancellationToken, Task>? BeforeSave { get; set; }

    public Func<LegacyImportPhase, CancellationToken, Task>? AfterBatch { get; set; }
}

public enum LegacyRunScope
{
    Full,
    Structure,
    Content,
}

// Reasons of the fix round (P1b review), next to the tree's skip reasons.
public static class LegacyImportReasons
{
    public const string HoldsOtherDocuments = "HoldsOtherDocuments";
    public const string RemovedHere = "RemovedHere";
    public const string ChangedHere = "ChangedHere";
    public const string DeletedInLegacy = "DeletedInLegacy";
    public const string HiddenInLegacy = "HiddenInLegacy";
    public const string Invalid = "Invalid";
    public const string TooLarge = "TooLarge";
    public const string Timeout = "Timeout";
    public const string NotModeratorInLegacy = "NotModeratorInLegacy";
    public const string BannedHere = "BannedHere";
}

// The import of one legacy group, run by the job worker (lease, heartbeat, retries, restart).
//
// A deliberate deviation from the job rule "a failed attempt never commits the handler's partial changes": a big group
// is written in batches, each in its own short transaction (ground rule), and each batch saves the run's phase, cursor
// and counts with its rows. An attempt that fails or is interrupted leaves its finished batches in place, and the next
// attempt resumes at the saved phase and cursor. Every write is keyed on a legacy id, so repeating a batch changes
// nothing. The worker still saves the job's own outcome. Blob copies happen before a batch's transaction; a batch that
// then fails leaves those blobs unreferenced.
//
// Logs (log sink and run log): phases, counts, legacy ids, error codes and exception type names, never a title, a name
// or a text.
public sealed class LegacyGroupImport(
    IServiceScopeFactory scopes,
    LegacyContentSource source,
    ILegacyImageSource images,
    IBlobStorage blobs,
    LegacyImportOptions options,
    LegacyImportBatchSizes sizes,
    LegacyOriginalLimits limits,
    LegacyImportHooks hooks,
    LegacyRunRows rows,
    LegacyProgress.PhaseProgress phaseProgress,
    ILogger<LegacyGroupImport> logger) : IJobHandler<LegacyGroupImportJob>
{
    // Per reason and attempt: beyond this, single ids are only counted; except the lines of what was overwritten or restored (ChangedHere, RemovedHere), which are ids only and all kept.
    private const int IdLinesPerReason = 100;

    // Postgres table names of the rows a batch locks (LockAsync); constants, never input.
    private static readonly Dictionary<string, string> LockStatements = new[] { "communities", "groups", "cases", "case_documents", "comments" }
        .ToDictionary(t => t, t => "SELECT 1 FROM " + t + " WHERE legacy_id = ANY({0}) FOR UPDATE");

    private readonly Dictionary<string, int> _idLines = [];

    // The run's version as this attempt last saw it; a batch that finds another fails (fix 9).
    private int _version;

    // ADR 0003: ModifiedOn is stamped from the batch's clock at its start; a phone that synced after the stamp and before the commit would miss the row
    // once the commit is later than the sync overlap (Mobile:SyncOverlapSeconds, 300). A batch that was open longer rolls back and runs once more in place.
    internal static readonly TimeSpan MaxStampToCommit = TimeSpan.FromSeconds(120);

    public Task ExecuteAsync(LegacyGroupImportJob job, CancellationToken ct) => RunAsync(job.RunId, LegacyRunScope.Full, ct);

    // I1, the structure import: the Communities, Group and Members phases of a run, which then ends as Done (no cases), so
    // a later import of the group from /dev starts its own run. A run interrupted half-way resumes at its phase and cursor.
    public Task RunStructureAsync(Guid runId, CancellationToken ct) => RunAsync(runId, LegacyRunScope.Structure, ct);

    // IMP1, the content import: the Cases, Images and Comments phases of a run on an already imported group, which then
    // ends as Done; the Visits phase never runs. The run starts at Cases (LegacyContentImport) and resumes at its phase and cursor.
    public Task RunContentAsync(Guid runId, CancellationToken ct) => RunAsync(runId, LegacyRunScope.Content, ct);

    private async Task RunAsync(Guid runId, LegacyRunScope scope, CancellationToken ct)
    {
        if (!source.IsConfigured)
        {
            throw new PermanentJobException("The legacy database is not configured.");
        }

        var run = await ReadRunAsync(runId, ct);
        _version = run.Version;
        logger.LogInformation("Legacy group import {RunId} of group {LegacyGroupId} at {Phase}", run.Id, run.LegacyGroupId, run.Phase);
        var group = await source.ReadGroupAsync(run.LegacyGroupId, ct) ?? throw new PermanentJobException("The legacy group was not found.");
        var home = LegacyHomeCommunity.Decide(group.Id, group.CommunityIds, options);
        if (scope != LegacyRunScope.Content && home.Kind == HomeCommunityKind.Undecided)
        {
            throw new PermanentJobException("Home community not decided for this group (several links, no LegacyImport:HomeCommunityByGroup entry).");
        }

        Dictionary<int, LegacyTreeNode>? nodes = null;
        while (run.Phase != LegacyImportPhase.Done)
        {
            ct.ThrowIfCancellationRequested();
            if (scope == LegacyRunScope.Structure && run.Phase > LegacyImportPhase.Members
                || scope == LegacyRunScope.Content && run.Phase > LegacyImportPhase.Comments)
            {
                await FinishAsync(run.Id, scope, ct);
                return;
            }

            if (run.Phase is LegacyImportPhase.Cases or LegacyImportPhase.Images or LegacyImportPhase.Comments or LegacyImportPhase.Visits && nodes is null)
            {
                nodes = LegacyTree.Classify(await source.ReadTreeAsync(group.Id, ct));
            }

            switch (run.Phase)
            {
                case LegacyImportPhase.Communities:
                    await CommunitiesAsync(run.Id, group, home, ct);
                    break;
                case LegacyImportPhase.Group:
                    await GroupAsync(run.Id, group, home, ct);
                    break;
                case LegacyImportPhase.Members:
                    await MembersAsync(run.Id, group.Id, ct);
                    break;
                case LegacyImportPhase.Cases:
                    await CasesAsync(run.Id, nodes!, ct);
                    break;
                case LegacyImportPhase.Comments:
                    await CommentsAsync(run.Id, nodes!, scope, ct);
                    break;
                case LegacyImportPhase.Images:
                    await ImagesAsync(run.Id, nodes!, ct);
                    break;
                case LegacyImportPhase.Visits:
                    await VisitsAsync(run.Id, nodes!, ct);
                    break;
            }

            run = await ReadRunAsync(run.Id, ct);
        }
    }

    private async Task CommunitiesAsync(Guid runId, LegacyGroupRow group, HomeCommunityDecision home, CancellationToken ct)
    {
        var ids = group.CommunityIds.Concat(home.CommunityLegacyId is { } mapped ? [mapped] : []).Distinct().ToList();
        var legacy = await source.ReadCommunitiesAsync(ids, ct);
        if (home.CommunityLegacyId is { } homeId && legacy.All(c => c.Id != homeId))
        {
            throw new PermanentJobException($"The home community (legacy id {homeId}) is not in the legacy database.");
        }

        await BatchAsync(runId, async (db, run, now) =>
        {
            var legacyIds = legacy.Select(c => c.Id).ToList();
            await LockAsync(db, "communities", legacyIds, ct);
            var nullableIds = legacyIds.Select(i => (int?)i).ToList();
            var existing = await db.Communities.Where(c => nullableIds.Contains(c.LegacyId)).ToDictionaryAsync(c => c.LegacyId!.Value, ct);
            var problems = new List<LegacyProblem>();
            foreach (var row in legacy.OrderBy(c => c.Id))
            {
                var name = LegacyUserMapping.Decode(row.Id, "name", row.Name, problems)?.Trim();
                if (existing.TryGetValue(row.Id, out var community))
                {
                    if (community.ChangedSinceImport)
                    {
                        run.Count("Community", LegacyRowOutcome.Kept);
                        Log(db, run, now, $"Community {row.Id} kept: changed in iPath since the last import.");
                        continue;
                    }

                    var renamed = community.Reimport(await FreeCommunityNameAsync(db, name, row.Id, community.Id, ct), now);
                    run.Count("Community", renamed ? LegacyRowOutcome.Updated : LegacyRowOutcome.Unchanged);
                    continue;
                }

                var description = LegacyUserMapping.Decode(row.Id, "description", row.Description, problems);
                db.Communities.Add(await NewCommunityAsync(db, name, description, row.Id, now, ct));
                run.Count("Community", LegacyRowOutcome.Imported);
                Log(db, run, now, $"Community {row.Id} imported.");
            }

            if (home.Kind == HomeCommunityKind.SystemDefault)
            {
                await EnsureDefaultCommunityAsync(db, run, now, ct);
            }

            run.Advance(LegacyImportPhase.Group);
        }, ct);
    }

    // The maintainer's rule: no link takes the system's default community; if there is none, one is created and made the default
    // through the system settings, which audit the change. A community that only has the default's name is never
    // adopted (fix 10): the import refuses, as the start does.
    private async Task EnsureDefaultCommunityAsync(AppDbContext db, LegacyImportRun run, DateTimeOffset now, CancellationToken ct)
    {
        var settings = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (settings?.DefaultCommunityId is { } id && await db.Communities.AnyAsync(c => c.Id == id, ct))
        {
            return;
        }

        var normalized = Community.Normalize(options.DefaultCommunityName);
        if (await db.Communities.AnyAsync(c => c.NormalizedName == normalized, ct))
        {
            throw new PermanentJobException(LegacyImportErrors.DefaultCommunityNameTaken.Description);
        }

        if (settings is null)
        {
            settings = SystemSettings.CreateDefaults();
            db.SystemSettings.Add(settings);
        }

        var slug = await FreeSlugAsync(db, Slug(options.DefaultCommunityName) ?? "ipath", "ipath", ct);
        var created = Community.Create(Guid.CreateVersion7(now), new CommunityValues(options.DefaultCommunityName, null, slug, null, false), now);
        if (created.IsFailure)
        {
            throw new PermanentJobException($"The default community cannot be created ({created.Error.Code}).");
        }

        db.Communities.Add(created.Value);
        run.Count("DefaultCommunity", LegacyRowOutcome.Imported);
        Log(db, run, now, "Default community created.");
        settings.SetDefaultCommunity(created.Value.Id, now);
        Log(db, run, now, "Default community set.");
    }

    private async Task GroupAsync(Guid runId, LegacyGroupRow legacy, HomeCommunityDecision home, CancellationToken ct) =>
        await BatchAsync(runId, async (db, run, now) =>
        {
            var homeId = home.Kind == HomeCommunityKind.Legacy
                ? await db.Communities.Where(c => c.LegacyId == home.CommunityLegacyId).Select(c => c.Id).SingleAsync(ct)
                : (await db.SystemSettings.SingleAsync(ct)).DefaultCommunityId!.Value;
            var problems = new List<LegacyProblem>();
            var name = LegacyUserMapping.Decode(legacy.Id, "name", legacy.Name, problems)?.Trim();
            var description = LegacyContentMapping.GroupDescriptionOf(legacy.Id, legacy.Info, problems);
            await LockAsync(db, "groups", [legacy.Id], ct);
            var group = await db.Groups.SingleOrDefaultAsync(g => g.LegacyId == legacy.Id, ct);
            if (group is null)
            {
                var created = Group.Import(Guid.CreateVersion7(now), homeId, await FreeGroupNameAsync(db, homeId, name, legacy.Id, null, ct), legacy.Id, now);
                if (created.IsFailure)
                {
                    throw new PermanentJobException($"The group cannot be imported ({created.Error.Code}).");
                }

                group = created.Value;
                group.ReimportDescription(description, now);
                db.Groups.Add(group);
                run.Count("Group", LegacyRowOutcome.Imported);
            }
            else if (group.ChangedSinceImport)
            {
                run.Count("Group", LegacyRowOutcome.Kept);
                Log(db, run, now, $"Group {legacy.Id} kept: changed in iPath since the last import.");
            }
            else
            {
                var before = group.Name;
                group.Reimport(await FreeGroupNameAsync(db, group.CommunityId, name, legacy.Id, group.Id, ct), now);
                var described = group.ReimportDescription(description, now);
                run.Count("Group", group.Name == before && !described ? LegacyRowOutcome.Unchanged : LegacyRowOutcome.Updated);
            }

            // I1 item 4: the blind opinions setting from the legacy cases' flags, counted in MySQL; a value set by hand stays,
            // and so does any mode but Never while a case here still has blind opinions on.
            var blindCase = await db.Cases.AnyAsync(c => c.GroupId == group.Id && c.CommentsHiddenUntilOwnComment, ct);
            CountBlindMode(run, group.ReimportBlindMode(Group.ModeFromLegacyFlags(legacy.Blind.Flagged, legacy.Blind.Total), blindCase, now));
            CountProblems(run, problems);

            // The other links are secondary: stored, no effect yet.
            var linked = await db.Communities.Where(c => c.LegacyId != null && legacy.CommunityIds.Contains(c.LegacyId.Value) && c.Id != group.CommunityId)
                .Select(c => c.Id)
                .ToListAsync(ct);
            var existing = await db.GroupCommunityLinks.Where(l => l.GroupId == group.Id).Select(l => l.CommunityId).ToListAsync(ct);
            foreach (var communityId in linked.Except(existing))
            {
                db.GroupCommunityLinks.Add(GroupCommunityLink.Link(Guid.CreateVersion7(now), group.Id, communityId));
                run.Count("SecondaryLink", LegacyRowOutcome.Imported);
            }

            run.ImportedGroup(group.Id);
            run.Advance(LegacyImportPhase.Members);
            Log(db, run, now, $"Group {legacy.Id}: home community set, {linked.Count} secondary link(s).");
        }, ct);

    // I1 item 3 and M1 "Agreed with the import owner", the old system wins for the rows the import wrote (GroupMember.ImportedOn set):
    // legacy status bit 4 mirrors as Moderator, any other status as Member, and an imported Moderator whose legacy status lost
    // the bit becomes a Member again. A missing row is added (also one removed in iPath: removals do not keep a legacy member
    // out), a moderator without a row gets one like any other (ImportedOn set). A row made in iPath (ImportedOn null) is never touched. A
    // Banned row, and a user banned from the group's community, are never overwritten, relaxed or re-added, and a Banned row
    // whose user is gone from legacy stays; those are counted as kept. Consultant is never set or cleared. No per-row audit.
    private async Task MembersAsync(Guid runId, int legacyGroupId, CancellationToken ct)
    {
        var current = await ReadRunAsync(runId, ct);
        var legacyMembers = await source.ReadMembersAsync(legacyGroupId, ct);
        foreach (var chunk in legacyMembers.Where(m => m.UserId > current.Cursor).Chunk(sizes.Members))
        {
            await BatchAsync(runId, async (db, run, now) =>
            {
                var groupId = run.GroupId!.Value;
                var users = await UsersAsync(db, chunk.Select(m => m.UserId), ct);
                var userIds = users.Values.ToList();
                var rows = await db.GroupMembers.Where(m => m.GroupId == groupId && userIds.Contains(m.UserId)).ToDictionaryAsync(m => m.UserId, ct);
                var communityId = await db.Groups.Where(g => g.Id == groupId).Select(g => g.CommunityId).SingleAsync(ct);
                var communityBanned = (await db.CommunityMemberships.AsNoTracking()
                        .Where(m => m.CommunityId == communityId && m.Role == CommunityRole.Banned && userIds.Contains(m.UserId))
                        .Select(m => m.UserId)
                        .ToListAsync(ct))
                    .ToHashSet();
                foreach (var member in chunk)
                {
                    if (!users.TryGetValue(member.UserId, out var userId))
                    {
                        run.Count("Member", LegacyRowOutcome.Skipped, "UserNotImported");
                        LogId(db, run, now, "UserNotImported", $"Member {member.UserId} skipped: the user is not imported.");
                        continue;
                    }

                    var moderator = LegacyContentMapping.IsModerator(member.Status);
                    var role = moderator ? GroupRole.Moderator : GroupRole.Member;
                    rows.TryGetValue(userId, out var row);
                    if (row?.Role == GroupRole.Banned || (row is null && communityBanned.Contains(userId)))
                    {
                        run.Count("Member", LegacyRowOutcome.Kept, LegacyImportReasons.BannedHere);
                        continue;
                    }

                    if (row is null)
                    {
                        db.GroupMembers.Add(GroupMember.Import(Guid.CreateVersion7(now), groupId, userId, role, now));
                        run.Count("Member", LegacyRowOutcome.Imported);
                        if (moderator)
                        {
                            run.Count("Moderator", LegacyRowOutcome.Imported);
                        }

                        continue;
                    }

                    run.Count("Member", LegacyRowOutcome.Unchanged);
                    if (row.ImportedOn is null || row.Role == role)
                    {
                        if (moderator)
                        {
                            run.Count("Moderator", LegacyRowOutcome.Unchanged);
                        }

                        continue;
                    }

                    row.Mirror(role);
                    if (moderator)
                    {
                        run.Count("Moderator", LegacyRowOutcome.Imported);
                    }
                    else
                    {
                        run.Count("Moderator", LegacyRowOutcome.Updated, LegacyImportReasons.NotModeratorInLegacy);
                    }
                }

                run.Progress(chunk[^1].UserId);
            }, ct);
        }

        await BatchAsync(runId, async (db, run, now) =>
        {
            var groupId = run.GroupId!.Value;
            var inLegacy = (await UsersAsync(db, legacyMembers.Select(m => m.UserId), ct)).Values.ToHashSet();
            var imported = await db.GroupMembers.Where(m => m.GroupId == groupId && m.ImportedOn != null).ToListAsync(ct);
            foreach (var member in imported.Where(m => !inLegacy.Contains(m.UserId)))
            {
                if (member.Role == GroupRole.Banned)
                {
                    run.Count("Member", LegacyRowOutcome.Kept, LegacyImportReasons.BannedHere);
                    continue;
                }

                if (member.Role == GroupRole.Moderator)
                {
                    run.Count("Moderator", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy);
                }

                db.GroupMembers.Remove(member);
                run.Count("Member", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy);
            }

            run.Advance(LegacyImportPhase.Cases);
            Log(db, run, now, Summary(run, "Member", "Moderator"));
        }, ct);
    }

    private async Task CasesAsync(Guid runId, Dictionary<int, LegacyTreeNode> nodes, CancellationToken ct)
    {
        var current = await ReadRunAsync(runId, ct);
        if (!current.Planned)
        {
            await PlanAsync(runId, nodes, ct);
        }

        var folders = nodes.Values.Where(n => n.Placement == LegacyPlacement.Folder).ToLookup(n => n.Case!.Value);
        var slides = nodes.Values.Where(n => n.Placement == LegacyPlacement.ExternalSlide).ToLookup(n => n.Case!.Value);
        var cases = nodes.Values.Where(n => n.Placement == LegacyPlacement.Case && n.Row.Id > current.Cursor).OrderBy(n => n.Row.Id).ToList();
        var caseTotal = nodes.Values.Count(n => n.Placement == LegacyPlacement.Case);
        var caseDone = caseTotal - cases.Count;
        phaseProgress.Report(LegacyImportPhase.Cases, caseDone, caseTotal);
        foreach (var chunk in cases.Chunk(sizes.Cases))
        {
            var payloads = await source.ReadPayloadsAsync(
                chunk.Select(c => c.Row.Id).Concat(chunk.SelectMany(c => folders[c.Row.Id].Concat(slides[c.Row.Id])).Select(f => f.Row.Id)).ToList(),
                ct);
            await BatchAsync(runId, async (db, run, now) =>
            {
                var group = await db.Groups.SingleAsync(g => g.Id == run.GroupId, ct);
                var owners = await UsersAsync(db, chunk.Select(c => c.Row.SenderId), ct);
                await LockAsync(db, "cases", chunk.Select(c => c.Row.Id).ToList(), ct);
                var legacyIds = chunk.Select(c => (int?)c.Row.Id).ToList();
                var existing = await db.Cases.Where(c => legacyIds.Contains(c.LegacyId)).ToDictionaryAsync(c => c.LegacyId!.Value, ct);
                var existingIds = existing.Values.Select(c => c.Id).ToList();
                var withNative = (await db.Comments.AsNoTracking().Where(c => existingIds.Contains(c.CaseId) && c.LegacyId == null).Select(c => c.CaseId).Distinct().ToListAsync(ct)).ToHashSet();
                var problems = new List<LegacyProblem>();
                foreach (var node in chunk)
                {
                    var id = node.Row.Id;
                    if (!owners.TryGetValue(node.Row.SenderId, out var ownerId))
                    {
                        run.Count("Case", LegacyRowOutcome.Skipped, "OwnerNotImported");
                        LogId(db, run, now, "OwnerNotImported", $"Case {id} skipped: its owner (legacy user {node.Row.SenderId}) is not imported.");
                        continue;
                    }

                    var (values, legacy) = LegacyContentMapping.CaseValuesOf(id, Fields(payloads, id, problems), problems);
                    if (legacy.CommentsHiddenUntilOwnComment && group.BlindOpinions == BlindOpinionsMode.Never)
                    {
                        // A group that never offers blind opinions has no case with them on: the legacy flag is not applied.
                        legacy = legacy with { CommentsHiddenUntilOwnComment = false };
                        run.Count("BlindFlag", LegacyRowOutcome.Skipped, "GroupNeverOffersBlindOpinions");
                    }

                    var state = LegacyContentMapping.CaseStateOf(node.Row.Status);
                    var legacyEntered = source.ToUtc(node.Row.Entered);
                    if (!existing.TryGetValue(id, out var @case))
                    {
                        var created = Case.Import(Guid.CreateVersion7(now), group.Id, ownerId, values, legacy, state, legacyEntered ?? now, id, now);
                        if (created.IsFailure)
                        {
                            Invalid(db, run, now, "Case", id, created.Error);
                            continue;
                        }

                        @case = created.Value;
                        db.Cases.Add(@case);
                        run.Count("Case", LegacyRowOutcome.Imported);
                        rows.Note("Case", id, LegacyRowOutcome.Imported);
                    }
                    else
                    {
                        var editedHere = @case.ChangedSinceImport;
                        var changed = @case.Reimport(ownerId, values, legacy, state, legacyEntered, now, withNative.Contains(@case.Id));
                        if (changed.IsFailure)
                        {
                            Invalid(db, run, now, "Case", id, changed.Error);
                        }
                        else
                        {
                            CountReimport(db, run, now, "Case", id, @case.Id, changed.Value, editedHere);
                        }
                    }

                    if (folders[id].Any())
                    {
                        await FoldersAsync(db, run, @case, folders[id].ToList(), payloads, now, problems, ct);
                        group.AllowFolders(now);
                    }

                    if (slides[id].Any())
                    {
                        await ExternalSlidesAsync(db, run, @case, slides[id].ToList(), payloads, now, problems, ct);
                    }
                }

                CountProblems(run, problems);
                run.Progress(chunk[^1].Row.Id);
            }, ct);
            caseDone += chunk.Length;
            phaseProgress.Report(LegacyImportPhase.Cases, caseDone, caseTotal);
        }

        // The group's blind opinions setting from its cases' legacy flags: Default above half, Optional with at least one,
        // else Never. A group whose setting someone set by hand keeps it (editing the description does not count).
        await BatchAsync(runId, async (db, run, now) =>
        {
            var group = await db.Groups.SingleAsync(g => g.Id == run.GroupId, ct);
            if (group.BlindOpinionsSetOn is not null)
            {
                return;
            }

            var total = await db.Cases.CountAsync(c => c.GroupId == group.Id, ct);
            var flagged = await db.Cases.CountAsync(c => c.GroupId == group.Id && c.CommentsHiddenUntilOwnComment, ct);
            group.ReimportBlindMode(Group.ModeFromLegacyFlags(flagged, total), flagged > 0, now);
        }, ct);
        await CasesDeletedInLegacyAsync(runId, nodes, ct);
        await DocumentsGoneInLegacyAsync(runId, nodes, ct);
        await BatchAsync(runId, (db, run, now) =>
        {
            run.Advance(LegacyImportPhase.Images);
            Log(db, run, now, Summary(run, "Case", "Folder", "ExternalSlide"));
            return Task.CompletedTask;
        }, ct);
    }

    // Parents before children, so each folder finds its parent document.
    private async Task FoldersAsync(
        AppDbContext db,
        LegacyImportRun run,
        Case @case,
        List<LegacyTreeNode> folders,
        Dictionary<int, LegacyPayload> payloads,
        DateTimeOffset now,
        List<LegacyProblem> problems,
        CancellationToken ct)
    {
        var byId = folders.ToDictionary(f => f.Row.Id);
        int Depth(LegacyTreeNode node) => node.Parent is { } parent && byId.TryGetValue(parent, out var up) ? Depth(up) + 1 : 0;
        await LockAsync(db, "case_documents", byId.Keys, ct);
        var legacyIds = folders.Select(f => (int?)f.Row.Id).ToList();
        var documents = await db.CaseDocuments.Where(d => legacyIds.Contains(d.LegacyId)).ToDictionaryAsync(d => d.LegacyId!.Value, ct);
        var removed = await RemovedContentAsync(db, LegacyRemovalKind.Document, byId.Keys, ct);
        foreach (var folder in folders.OrderBy(Depth).ThenBy(f => f.Row.Id))
        {
            var id = folder.Row.Id;
            var (title, description) = LegacyContentMapping.FolderOf(id, Fields(payloads, id, problems), problems);
            if (documents.TryGetValue(id, out var document))
            {
                var changed = document.SortOrder != folder.SortOrder || document.Title != title || document.Description != description;
                var reimported = document.ReimportFolder(folder.SortOrder, title, description);
                if (reimported.IsFailure)
                {
                    Invalid(db, run, now, "Folder", id, reimported.Error);
                    continue;
                }

                run.Count("Folder", changed ? LegacyRowOutcome.Updated : LegacyRowOutcome.Unchanged);
                if (changed)
                {
                    rows.Note("Folder", id, LegacyRowOutcome.Updated);
                }

                continue;
            }

            CaseDocument? parent = null;
            if (folder.Parent is { } parentId && !documents.TryGetValue(parentId, out parent))
            {
                run.Count("Folder", LegacyRowOutcome.Skipped, "FolderNotImported");
                continue;
            }

            var created = CaseDocument.Folder(Guid.CreateVersion7(now), @case.Id, parent, folder.SortOrder, title, description, id);
            if (created.IsFailure)
            {
                Invalid(db, run, now, "Folder", id, created.Error);
                continue;
            }

            db.CaseDocuments.Add(created.Value);
            documents[id] = created.Value;
            CountCreated(db, run, now, "Folder", id, @case.Id, removed);
        }
    }

    // After the case's folders, so a slide in a folder finds it. A slide whose address is not an absolute http(s) URL is
    // skipped and counted; one imported earlier then stays as it was.
    private async Task ExternalSlidesAsync(
        AppDbContext db,
        LegacyImportRun run,
        Case @case,
        List<LegacyTreeNode> slides,
        Dictionary<int, LegacyPayload> payloads,
        DateTimeOffset now,
        List<LegacyProblem> problems,
        CancellationToken ct)
    {
        var ids = slides.Select(f => f.Row.Id).ToList();
        await LockAsync(db, "case_documents", ids, ct);
        var legacyIds = ids.Concat(slides.Select(f => f.Parent).OfType<int>()).Distinct().Select(i => (int?)i).ToList();
        var documents = await db.CaseDocuments.Where(d => legacyIds.Contains(d.LegacyId)).ToDictionaryAsync(d => d.LegacyId!.Value, ct);

        // Folders added in this batch are not saved yet: the query above does not see them.
        foreach (var added in db.CaseDocuments.Local.Where(d => d.LegacyId is { } legacyId && legacyIds.Contains(legacyId)))
        {
            documents.TryAdd(added.LegacyId!.Value, added);
        }

        var removed = await RemovedContentAsync(db, LegacyRemovalKind.Document, ids, ct);
        foreach (var slide in slides.OrderBy(f => f.Row.Id))
        {
            var id = slide.Row.Id;
            var (title, url) = LegacyContentMapping.ExternalSlideOf(id, Fields(payloads, id, problems), problems);
            if (!CaseDocument.TryParseSlideUrl(url, out _))
            {
                run.Count("ExternalSlide", LegacyRowOutcome.Skipped, "UrlInvalid");
                LogId(db, run, now, "SlideUrlInvalid", $"External slide {id} skipped: its address is not an absolute http(s) URL.");
                continue;
            }

            if (documents.TryGetValue(id, out var document))
            {
                var reimported = document.ReimportExternalSlide(slide.SortOrder, title, url);
                if (reimported.IsFailure)
                {
                    Invalid(db, run, now, "ExternalSlide", id, reimported.Error);
                    continue;
                }

                run.Count("ExternalSlide", reimported.Value ? LegacyRowOutcome.Updated : LegacyRowOutcome.Unchanged);
                if (reimported.Value)
                {
                    rows.Note("ExternalSlide", id, LegacyRowOutcome.Updated);
                }

                continue;
            }

            CaseDocument? parent = null;
            if (slide.Parent is { } parentId && !documents.TryGetValue(parentId, out parent))
            {
                run.Count("ExternalSlide", LegacyRowOutcome.Skipped, "FolderNotImported");
                continue;
            }

            var created = CaseDocument.ExternalSlide(Guid.CreateVersion7(now), @case.Id, parent, slide.SortOrder, title, url, id);
            if (created.IsFailure)
            {
                Invalid(db, run, now, "ExternalSlide", id, created.Error);
                continue;
            }

            db.CaseDocuments.Add(created.Value);
            documents[id] = created.Value;
            CountCreated(db, run, now, "ExternalSlide", id, @case.Id, removed);
        }
    }

    // Fix 2: a case the import wrote and the old iPath deleted since goes to Removed, edited in iPath or not (OW1).
    private async Task CasesDeletedInLegacyAsync(Guid runId, Dictionary<int, LegacyTreeNode> nodes, CancellationToken ct)
    {
        var deleted = nodes.Values
            .Where(n => n.Row.Class == LegacyTree.CaseClass && n.Reason is LegacySkipReason.Deleted or LegacySkipReason.InsideDeleted)
            .Select(n => n.Row.Id)
            .ToList();
        var present = await ExistingAsync(deleted, (db, ids) => db.Cases.Where(c => ids.Contains(c.LegacyId) && c.State != CaseState.Removed).Select(c => c.LegacyId!.Value), ct);
        foreach (var chunk in present.Order().Chunk(sizes.Cases))
        {
            await BatchAsync(runId, async (db, run, now) =>
            {
                await LockAsync(db, "cases", chunk, ct);
                var legacyIds = chunk.Select(i => (int?)i).ToList();
                foreach (var @case in (await db.Cases.Where(c => legacyIds.Contains(c.LegacyId) && c.State != CaseState.Removed).ToListAsync(ct)).OrderBy(c => c.LegacyId))
                {
                    var id = @case.LegacyId!.Value;
                    var removed = @case.RemoveDeletedInLegacy(now);
                    if (removed.IsFailure)
                    {
                        Invalid(db, run, now, "Case", id, removed.Error);
                        continue;
                    }

                    run.Count("Case", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy);
                    LogId(db, run, now, LegacyImportReasons.DeletedInLegacy, $"Case {id} removed: deleted in the old iPath.");
                }
            }, ct);
        }
    }

    // Fixes 2 and 3: a folder or image the import wrote and the old iPath deleted or hid since is removed, one case per
    // batch so a folder and its contents go together. A folder that holds a document from elsewhere stays and is listed.
    private async Task DocumentsGoneInLegacyAsync(Guid runId, Dictionary<int, LegacyTreeNode> nodes, CancellationToken ct)
    {
        var gone = nodes.Values
            .Where(n => LegacyTree.IsGoneFromCase(n) && n.Row.Class is LegacyTree.FolderClass or LegacyTree.ImageClass or LegacyTree.FileClass or LegacyTree.DotslideClass)
            .ToDictionary(n => n.Row.Id);
        var present = await ExistingAsync(gone.Keys.ToList(), (db, ids) => db.CaseDocuments.Where(d => ids.Contains(d.LegacyId)).Select(d => d.LegacyId!.Value), ct);
        var byCase = present.Select(id => gone[id]).GroupBy(n => n.Case!.Value).OrderBy(g => g.Key).ToList();
        foreach (var chunk in byCase.Chunk(sizes.Cases))
        {
            await BatchAsync(runId, async (db, run, now) =>
            {
                var ids = chunk.SelectMany(g => g).Select(n => n.Row.Id).ToList();
                await LockAsync(db, "case_documents", ids, ct);
                var legacyIds = ids.Select(i => (int?)i).ToList();
                var documents = await db.CaseDocuments.Where(d => legacyIds.Contains(d.LegacyId)).ToListAsync(ct);
                var removing = documents.Select(d => d.Id).ToHashSet();
                var folderIds = documents.Where(d => d.Kind == CaseDocumentKind.Folder).Select(d => (Guid?)d.Id).ToList();
                var children = await db.CaseDocuments.AsNoTracking().Where(d => folderIds.Contains(d.ParentId)).Select(d => new { d.Id, d.ParentId }).ToListAsync(ct);
                var keep = new HashSet<Guid>();
                bool more;
                do
                {
                    more = false;
                    foreach (var child in children.Where(c => !removing.Contains(c.Id) || keep.Contains(c.Id)))
                    {
                        more |= keep.Add(child.ParentId!.Value);
                    }
                }
                while (more);

                var touched = new HashSet<Guid>();
                foreach (var document in documents.OrderBy(d => d.LegacyId))
                {
                    var id = document.LegacyId!.Value;
                    var kind = document.Kind.ToString();
                    var reason = gone[id].Reason is LegacySkipReason.Hidden or LegacySkipReason.InsideHidden
                        ? LegacyImportReasons.HiddenInLegacy
                        : LegacyImportReasons.DeletedInLegacy;
                    if (keep.Contains(document.Id))
                    {
                        run.Count(kind, LegacyRowOutcome.Skipped, LegacyImportReasons.HoldsOtherDocuments);
                        LogId(db, run, now, $"{kind}{LegacyImportReasons.HoldsOtherDocuments}", $"{kind} {id} not removed: gone in the old iPath ({reason}), but it holds documents from elsewhere.");
                        continue;
                    }

                    db.CaseDocuments.Remove(document);
                    touched.Add(document.CaseId);
                    run.Count(kind, LegacyRowOutcome.Updated, reason);
                    LogId(db, run, now, reason, $"{kind} {id} removed: {(reason == LegacyImportReasons.HiddenInLegacy ? "hidden" : "deleted")} in the old iPath.");
                }

                await TouchCasesAsync(db, chunk.Select(g => g.Key).ToList(), touched, now, ct);
            }, ct);
        }
    }

    // A removal leaves no stamp on the case, and the phone's sync learns of a change from the stamps: each case that lost a document
    // is marked modified once per save (no Version; see Case.DocumentsChangedByImport).
    private static async Task TouchCasesAsync(AppDbContext db, List<int> legacyCases, HashSet<Guid> caseIds, DateTimeOffset now, CancellationToken ct)
    {
        if (caseIds.Count == 0)
        {
            return;
        }

        await LockAsync(db, "cases", legacyCases, ct);
        foreach (var @case in await db.Cases.Where(c => caseIds.Contains(c.Id)).ToListAsync(ct))
        {
            db.MarkCaseChanged(@case, now);
        }
    }

    // Once per run: what is left out, counted by reason, and the review list with the root folders' titles.
    private async Task PlanAsync(Guid runId, Dictionary<int, LegacyTreeNode> nodes, CancellationToken ct)
    {
        var review = nodes.Values.Where(n => n.Placement is LegacyPlacement.GroupRootFolder or LegacyPlacement.NestedCase).OrderBy(n => n.Row.Id).ToList();
        var payloads = await source.ReadPayloadsAsync(review.Where(n => n.Placement == LegacyPlacement.GroupRootFolder).Select(n => n.Row.Id).ToList(), ct);
        var counts = LegacyTree.ReviewCounts(nodes.Values);
        await BatchAsync(runId, (db, run, now) =>
        {
            var problems = new List<LegacyProblem>();
            foreach (var item in review)
            {
                var kind = item.Placement == LegacyPlacement.GroupRootFolder ? LegacyReviewKind.GroupRootFolder : LegacyReviewKind.NestedCase;
                var title = kind == LegacyReviewKind.GroupRootFolder ? LegacyContentMapping.GroupRootFolderTitle(Fields(payloads, item.Row.Id, problems)) : null;
                var (cases, imageCount) = counts.GetValueOrDefault(item.Row.Id);
                db.LegacyImportReviewItems.Add(new LegacyImportReviewItem(
                    Guid.CreateVersion7(now),
                    run.Id,
                    kind,
                    item.Row.Id,
                    kind == LegacyReviewKind.NestedCase ? item.Case : null,
                    title,
                    cases,
                    imageCount));
                run.Count("Review", LegacyRowOutcome.Skipped, kind.ToString());
            }

            foreach (var skipped in nodes.Values.Where(n => n.Placement == LegacyPlacement.Skipped).GroupBy(n => n.Reason!))
            {
                run.Count("Object", LegacyRowOutcome.Skipped, skipped.Key, skipped.Count());
            }

            run.MarkPlanned();
            Log(db, run, now, $"Tree read: {nodes.Count} objects, {nodes.Values.Count(n => n.Placement == LegacyPlacement.Case)} cases, {review.Count} item(s) for review.");
            return Task.CompletedTask;
        }, ct);
    }

    private async Task CommentsAsync(Guid runId, Dictionary<int, LegacyTreeNode> nodes, LegacyRunScope scope, CancellationToken ct)
    {
        var current = await ReadRunAsync(runId, ct);
        var objectsByCase = nodes.Values
            .Where(n => n.Case is not null
                && (n.Placement is LegacyPlacement.Case or LegacyPlacement.Folder or LegacyPlacement.Image or LegacyPlacement.File or LegacyPlacement.ExternalSlide
                    || LegacyTree.IsGoneFromCase(n)
                    || LegacyTree.IsUnsupportedClass(n)))
            .ToLookup(n => n.Case!.Value, n => n.Row.Id);
        var imagesByCase = nodes.Values.Where(n => n.Placement == LegacyPlacement.Image).ToLookup(n => n.Case!.Value);
        var goneImagesByCase = nodes.Values.Where(n => n.Case is not null && n.Row.Class == LegacyTree.ImageClass && LegacyTree.IsGoneFromCase(n)).ToLookup(n => n.Case!.Value);
        var cases = nodes.Values.Where(n => n.Placement == LegacyPlacement.Case && n.Row.Id > current.Cursor).Select(n => n.Row.Id).Order().ToList();
        var caseTotal = nodes.Values.Count(n => n.Placement == LegacyPlacement.Case);
        var caseDone = caseTotal - cases.Count;
        phaseProgress.Report(LegacyImportPhase.Comments, caseDone, caseTotal);
        foreach (var chunk in cases.Chunk(sizes.Cases))
        {
            var caseOfObject = chunk.SelectMany(c => objectsByCase[c].Select(o => (Object: o, Case: c))).ToDictionary(x => x.Object, x => x.Case);
            var annotations = new List<LegacyAnnotationRow>();
            foreach (var ids in caseOfObject.Keys.Chunk(1000))
            {
                annotations.AddRange(await source.ReadAnnotationsAsync(ids, ct));
            }

            var problems = new List<LegacyProblem>();
            var imageComments = await ReadImageCommentsAsync(chunk.SelectMany(c => imagesByCase[c]).ToList(), problems, ct);
            var goneImages = chunk.SelectMany(c => goneImagesByCase[c]).ToList();

            await BatchAsync(runId, async (db, run, now) =>
            {
                var legacyCases = chunk.Select(c => (int?)c).ToList();
                var caseIds = await db.Cases.Where(c => legacyCases.Contains(c.LegacyId)).ToDictionaryAsync(c => c.LegacyId!.Value, c => c.Id, ct);
                var authors = await UsersAsync(db, annotations.Select(a => a.SenderId).Concat(imageComments.Select(i => i.Node.Row.SenderId)), ct);
                var commentIds = annotations.Select(a => a.Id)
                    .Concat(imageComments.Select(i => ImageCommentId(i.Node.Row.Id)))
                    .Concat(goneImages.Select(n => ImageCommentId(n.Row.Id)))
                    .ToList();
                await LockAsync(db, "comments", commentIds, ct);
                var legacyIds = commentIds.Select(i => (int?)i).ToList();
                var existing = await db.Comments.Where(c => legacyIds.Contains(c.LegacyId)).ToDictionaryAsync(c => c.LegacyId!.Value, ct);
                var removed = await RemovedContentAsync(db, LegacyRemovalKind.Comment, commentIds, ct);
                var objectIds = annotations.Select(a => (int?)a.ObjectId).Concat(imageComments.Select(i => (int?)i.Node.Row.Id)).Distinct().ToList();
                var documents = await db.CaseDocuments.AsNoTracking()
                    .Where(d => objectIds.Contains(d.LegacyId))
                    .Select(d => new { LegacyId = d.LegacyId!.Value, d.Id, d.CaseId })
                    .ToDictionaryAsync(d => d.LegacyId, d => (d.Id, d.CaseId), ct);
                foreach (var annotation in annotations.OrderBy(a => a.Id))
                {
                    var objectNode = nodes[annotation.ObjectId];
                    var gone = LegacyContentMapping.IsDeletedAnnotation(annotation.Status) ? "Deleted"
                        : LegacyTree.IsGoneFromCase(objectNode) ? (objectNode.Reason is LegacySkipReason.Hidden or LegacySkipReason.InsideHidden ? "Hidden" : "Deleted")
                        : null;
                    if (gone is not null)
                    {
                        CommentGoneInLegacy(db, run, now, "Comment", annotation.Id, existing.GetValueOrDefault(annotation.Id), gone);
                        continue;
                    }

                    if (!caseIds.TryGetValue(caseOfObject[annotation.ObjectId], out var caseId))
                    {
                        run.Count("Comment", LegacyRowOutcome.Skipped, "CaseNotImported");
                        continue;
                    }

                    if (!authors.TryGetValue(annotation.SenderId, out var authorId))
                    {
                        run.Count("Comment", LegacyRowOutcome.Skipped, "AuthorNotImported");
                        LogId(db, run, now, "AuthorNotImported", $"Comment {annotation.Id} skipped: its author (legacy user {annotation.SenderId}) is not imported.");
                        continue;
                    }

                    var data = LegacyContentMapping.Fields(annotation.Id, annotation.Data, problems);
                    var (text, type) = LegacyContentMapping.AnnotationOf(annotation.Id, data, problems);
                    if (text is null)
                    {
                        run.Count("Comment", LegacyRowOutcome.Skipped, "NoText");
                        continue;
                    }

                    var postedOn = source.ToUtc(annotation.Entered) ?? now;

                    // On a document of the case: kept as the comment's document. On an object not imported as a
                    // document (another class, an unsupported image type, an invalid slide address): on the case.
                    Guid? documentId = null;
                    var onCase = objectNode.Placement == LegacyPlacement.Case;
                    if (!onCase && documents.TryGetValue(annotation.ObjectId, out var document) && document.CaseId == caseId)
                    {
                        documentId = document.Id;
                    }
                    else if (!onCase)
                    {
                        run.Count("CommentMovedToCase", LegacyRowOutcome.Updated, objectNode.Reason ?? "DocumentNotImported");
                    }

                    WriteComment(db, run, now, existing, removed, new CommentWrite("Comment", annotation.Id, annotation.Id, caseId, documentId, authorId, text, postedOn, type, annotation.Status, null));
                }

                foreach (var image in goneImages.OrderBy(n => n.Row.Id))
                {
                    var reason = image.Reason is LegacySkipReason.Hidden or LegacySkipReason.InsideHidden ? "Hidden" : "Deleted";
                    CommentGoneInLegacy(db, run, now, ImageCommentKind, image.Row.Id, existing.GetValueOrDefault(ImageCommentId(image.Row.Id)), reason, quietWithout: true);
                }

                foreach (var item in imageComments.OrderBy(i => i.Node.Row.Id))
                {
                    WriteImageComment(db, run, now, item, caseIds, authors, documents, existing, removed, caseOfObject, legacyCase => nodes[legacyCase].Row.Entered);
                }

                CountProblems(run, problems);
                run.Progress(chunk[^1]);
            }, ct);
            caseDone += chunk.Length;
            phaseProgress.Report(LegacyImportPhase.Comments, caseDone, caseTotal);
        }

        await BatchAsync(runId, (db, run, now) =>
        {
            Log(db, run, now, Summary(run, "Comment", "CommentMovedToCase", ImageCommentKind));
            if (scope == LegacyRunScope.Content)
            {
                EndRun(db, run, now, "Content import finished (no visits).");
            }
            else
            {
                run.Advance(LegacyImportPhase.Visits);
            }

            return Task.CompletedTask;
        }, ct);
    }

    private const string ImageCommentKind = "ImageComment";

    // An image's own legacy comment is keyed on the image's legacy id, made negative: annotation ids are positive, so the
    // two namespaces never meet in Comment.LegacyId (unique, no new column).
    private static int ImageCommentId(int imageLegacyId) => -imageLegacyId;

    private sealed record ImageComment(LegacyTreeNode Node, string? Text, bool EqualsCaption);

    private async Task<List<ImageComment>> ReadImageCommentsAsync(List<LegacyTreeNode> images, List<LegacyProblem> problems, CancellationToken ct)
    {
        var comments = new List<ImageComment>();
        foreach (var batch in images.Chunk(1000))
        {
            var payloads = await source.ReadPayloadsAsync(batch.Select(n => n.Row.Id).ToList(), ct);
            foreach (var node in batch)
            {
                // The payload's own problems (not XML, decoding) were counted by the Images phase: only the comment's own count here.
                var own = new List<LegacyProblem>();
                var (text, equalsCaption) = LegacyContentMapping.ImageCommentOf(node.Row.Id, Fields(payloads, node.Row.Id, []), own);
                problems.AddRange(own);
                comments.Add(new ImageComment(node, text, equalsCaption));
            }
        }

        return comments;
    }

    // IMP2A: the image's comment becomes a case Comment on that image, by the image's sender, dated by the image. Same
    // write as an annotation (OW1: overwritten, restored, tombstoned when gone); a comment the old iPath no longer has, or
    // that now says what the caption says, is tombstoned if it was imported before.
    private void WriteImageComment(
        AppDbContext db,
        LegacyImportRun run,
        DateTimeOffset now,
        ImageComment item,
        Dictionary<int, Guid> caseIds,
        Dictionary<int, Guid> authors,
        Dictionary<int, (Guid Id, Guid CaseId)> documents,
        Dictionary<int, Comment> existing,
        Dictionary<int, LegacyRemoval> removed,
        Dictionary<int, int> caseOfObject,
        Func<int, DateTime?> caseEntered)
    {
        var imageId = item.Node.Row.Id;
        var legacyId = ImageCommentId(imageId);
        var before = existing.GetValueOrDefault(legacyId);
        if (item.Text is null)
        {
            CommentGoneInLegacy(db, run, now, ImageCommentKind, imageId, before, "Deleted", quietWithout: true);
            return;
        }

        if (item.EqualsCaption)
        {
            CommentGoneInLegacy(db, run, now, ImageCommentKind, imageId, before, "EqualsCaption");
            return;
        }

        if (!caseIds.TryGetValue(caseOfObject[imageId], out var caseId))
        {
            run.Count(ImageCommentKind, LegacyRowOutcome.Skipped, "CaseNotImported");
            return;
        }

        if (!documents.TryGetValue(imageId, out var document) || document.CaseId != caseId)
        {
            run.Count(ImageCommentKind, LegacyRowOutcome.Skipped, "DocumentNotImported");
            return;
        }

        if (!authors.TryGetValue(item.Node.Row.SenderId, out var authorId))
        {
            run.Count(ImageCommentKind, LegacyRowOutcome.Skipped, "AuthorNotImported");
            LogId(db, run, now, "AuthorNotImported", $"Image comment {imageId} skipped: its author (legacy user {item.Node.Row.SenderId}) is not imported.");
            return;
        }

        var postedOn = source.ToUtc(item.Node.Row.Entered) ?? before?.PostedOn ?? source.ToUtc(caseEntered(caseOfObject[imageId])) ?? now;
        WriteComment(db, run, now, existing, removed, new CommentWrite(ImageCommentKind, legacyId, imageId, caseId, document.Id, authorId, item.Text, postedOn, null, null, CommentType.Comment));
    }

    // DisplayId: what the log line names (the annotation's id, or the image's); LegacyId is the key in Comment.LegacyId.
    private sealed record CommentWrite(
        string Kind,
        int LegacyId,
        int DisplayId,
        Guid CaseId,
        Guid? DocumentId,
        Guid AuthorId,
        string Text,
        DateTimeOffset PostedOn,
        string? LegacyType,
        int? LegacyStatus,
        CommentType? Type);

    private void WriteComment(AppDbContext db, LegacyImportRun run, DateTimeOffset now, Dictionary<int, Comment> existing, Dictionary<int, LegacyRemoval> removed, CommentWrite write)
    {
        if (!existing.TryGetValue(write.LegacyId, out var comment))
        {
            var created = Comment.Import(Guid.CreateVersion7(now), write.CaseId, write.DocumentId, write.AuthorId, write.Text, write.PostedOn, write.LegacyType, write.LegacyStatus, write.LegacyId, now, write.Type);
            if (created.IsFailure)
            {
                Invalid(db, run, now, write.Kind, write.DisplayId, created.Error);
                return;
            }

            db.Comments.Add(created.Value);
            if (removed.Remove(write.LegacyId, out var removal))
            {
                db.LegacyRemovals.Remove(removal);
                CountRestored(db, run, now, write.Kind, write.DisplayId, write.CaseId);
            }
            else
            {
                run.Count(write.Kind, LegacyRowOutcome.Imported);
                rows.Note(write.Kind, write.DisplayId, LegacyRowOutcome.Imported);
            }

            return;
        }

        var editedHere = comment.ChangedSinceImport;
        var changed = comment.Reimport(write.CaseId, write.DocumentId, write.AuthorId, write.Text, write.PostedOn, write.LegacyType, write.LegacyStatus, now);
        if (changed.IsFailure)
        {
            Invalid(db, run, now, write.Kind, write.DisplayId, changed.Error);
            return;
        }

        if (changed.Value == ReimportChange.Restored && removed.Remove(write.LegacyId, out var restoredRemoval))
        {
            db.LegacyRemovals.Remove(restoredRemoval);
        }

        CountReimport(db, run, now, write.Kind, write.DisplayId, write.CaseId, changed.Value, editedHere);
    }

    // A deleted annotation, an image comment the old iPath dropped, or one on an object deleted or hidden in legacy: never
    // imported; one imported earlier is tombstoned, edited in iPath or not (fix 2, OW1; K1b: a tombstone, no longer a delete).
    // reason: Deleted, Hidden or EqualsCaption. quietWithout: nothing is counted when there is no earlier comment (most images have none).
    private void CommentGoneInLegacy(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string kind, int displayId, Comment? comment, string reason, bool quietWithout = false)
    {
        if (comment is null)
        {
            if (!quietWithout)
            {
                run.Count(kind, LegacyRowOutcome.Skipped, reason);
            }

            return;
        }

        var gone = reason switch
        {
            "Hidden" => LegacyImportReasons.HiddenInLegacy,
            "EqualsCaption" => reason,
            _ => LegacyImportReasons.DeletedInLegacy,
        };
        if (comment.IsRemoved)
        {
            run.Count(kind, LegacyRowOutcome.Unchanged);
            return;
        }

        // K1b (the import owner): a tombstone, not a delete, so the comment keeps its place in the thread and its response row is not dropped by the cascade.
        comment.RemoveByImport(now);
        run.Count(kind, LegacyRowOutcome.Updated, gone);
        var what = reason switch
        {
            "Hidden" => "hidden in the old iPath",
            "EqualsCaption" => "equal to the image caption now",
            _ => "deleted in the old iPath",
        };
        LogId(db, run, now, gone, $"{(kind == ImageCommentKind ? "Image comment" : kind)} {displayId} tombstoned: {what}.");
    }

    // The maintainer's finding 5: every legacy last visit of an imported case by an imported user, one CaseVisit per (user, case),
    // and (fix round) of its imported documents, one CaseDocumentVisit per (user, document); the newer time wins, so a
    // re-import never moves a visit back.
    private async Task VisitsAsync(Guid runId, Dictionary<int, LegacyTreeNode> nodes, CancellationToken ct)
    {
        var current = await ReadRunAsync(runId, ct);
        var documents = nodes.Values
            .Where(n => n.Placement is LegacyPlacement.Folder or LegacyPlacement.Image or LegacyPlacement.File or LegacyPlacement.ExternalSlide)
            .ToLookup(n => n.Case!.Value, n => n.Row.Id);
        var cases = nodes.Values.Where(n => n.Placement == LegacyPlacement.Case && n.Row.Id > current.Cursor).Select(n => n.Row.Id).Order().ToList();
        foreach (var chunk in cases.Chunk(sizes.Cases))
        {
            var caseSet = chunk.ToHashSet();
            var rows = await source.ReadLastVisitsAsync(chunk.Concat(chunk.SelectMany(c => documents[c])).ToList(), ct);
            await BatchAsync(
                runId,
                async (db, run, now) =>
                {
                    await WriteCaseVisitsAsync(db, run, chunk, rows.Where(r => caseSet.Contains(r.ObjectId)).ToList(), ct);
                    await WriteDocumentVisitsAsync(db, run, rows.Where(r => !caseSet.Contains(r.ObjectId)).ToList(), ct);
                    run.Progress(chunk[^1]);
                },
                ct);
        }

        await BatchAsync(runId, (db, run, now) =>
        {
            Log(db, run, now, Summary(run, "Visit", "DocumentVisit"));
            EndRun(db, run, now, "Import finished.");
            return Task.CompletedTask;
        }, ct);
    }

    private static void CountBlindMode(LegacyImportRun run, BlindModeReimport outcome) =>
        run.Count("BlindOpinions", outcome switch
        {
            BlindModeReimport.Updated => LegacyRowOutcome.Updated,
            BlindModeReimport.Unchanged => LegacyRowOutcome.Unchanged,
            _ => LegacyRowOutcome.Kept,
        }, outcome == BlindModeReimport.KeptBlindCaseExists ? "BlindCaseExists" : null);

    // The end of a structure-only or content-only run: its one audit entry, as a full run records it.
    private Task FinishAsync(Guid runId, LegacyRunScope scope, CancellationToken ct) =>
        BatchAsync(runId, (db, run, now) =>
        {
            EndRun(db, run, now, scope == LegacyRunScope.Structure ? "Structure import finished (no cases)." : "Content import finished (no visits).");
            return Task.CompletedTask;
        }, ct);

    private void EndRun(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string text)
    {
        db.Record(new LegacyGroupImported(
            run.Id,
            run.LegacyGroupId,
            run.GroupId,
            run.StartedBy,
            run.Counts().GroupBy(c => $"{c.Kind}.{c.Outcome}").ToDictionary(g => g.Key, g => g.Sum(c => c.Count)),
            now));
        run.Finish(now);
        Log(db, run, now, text);
    }

    private async Task WriteCaseVisitsAsync(AppDbContext db, LegacyImportRun run, int[] chunk, List<LegacyLastVisitRow> rows, CancellationToken ct)
    {
        var legacyCases = chunk.Select(c => (int?)c).ToList();
        var caseIds = await db.Cases.Where(c => legacyCases.Contains(c.LegacyId)).ToDictionaryAsync(c => c.LegacyId!.Value, c => c.Id, ct);
        var targets = caseIds.Values.ToList();
        var existing = await db.CaseVisits.Where(v => targets.Contains(v.CaseId)).ToDictionaryAsync(v => (v.UserId, v.CaseId), ct);
        var counts = new VisitCounts();
        foreach (var ((userId, caseId), visitedOn) in await LatestAsync(db, rows, caseIds, "CaseNotImported", counts, ct))
        {
            if (existing.TryGetValue((userId, caseId), out var visit))
            {
                counts.Add(visit.Visit(visitedOn) ? LegacyRowOutcome.Updated : LegacyRowOutcome.Unchanged);
                continue;
            }

            db.CaseVisits.Add(CaseVisit.Record(Guid.CreateVersion7(visitedOn), userId, caseId, visitedOn));
            counts.Add(LegacyRowOutcome.Imported);
        }

        counts.WriteTo(run, "Visit");
    }

    private async Task WriteDocumentVisitsAsync(AppDbContext db, LegacyImportRun run, List<LegacyLastVisitRow> rows, CancellationToken ct)
    {
        var legacyIds = rows.Select(r => (int?)r.ObjectId).Distinct().ToList();
        var documentIds = await db.CaseDocuments.Where(d => legacyIds.Contains(d.LegacyId)).ToDictionaryAsync(d => d.LegacyId!.Value, d => d.Id, ct);
        var targets = documentIds.Values.ToList();
        var existing = await db.CaseDocumentVisits.Where(v => targets.Contains(v.DocumentId)).ToDictionaryAsync(v => (v.UserId, v.DocumentId), ct);
        var counts = new VisitCounts();
        foreach (var ((userId, documentId), visitedOn) in await LatestAsync(db, rows, documentIds, "DocumentNotImported", counts, ct))
        {
            if (existing.TryGetValue((userId, documentId), out var visit))
            {
                counts.Add(visit.Visit(visitedOn) ? LegacyRowOutcome.Updated : LegacyRowOutcome.Unchanged);
                continue;
            }

            db.CaseDocumentVisits.Add(CaseDocumentVisit.Record(Guid.CreateVersion7(visitedOn), userId, documentId, visitedOn));
            counts.Add(LegacyRowOutcome.Imported);
        }

        counts.WriteTo(run, "DocumentVisit");
    }

    // Per (account, target) the newest visit of the rows whose user and object are imported; the rest counted as skipped.
    private async Task<Dictionary<(Guid UserId, Guid TargetId), DateTimeOffset>> LatestAsync(
        AppDbContext db,
        List<LegacyLastVisitRow> rows,
        Dictionary<int, Guid> targets,
        string targetMissing,
        VisitCounts counts,
        CancellationToken ct)
    {
        var users = await UsersAsync(db, rows.Select(r => r.UserId), ct);
        var latest = new Dictionary<(Guid UserId, Guid TargetId), DateTimeOffset>();
        foreach (var row in rows)
        {
            if (!targets.TryGetValue(row.ObjectId, out var targetId))
            {
                counts.Add(LegacyRowOutcome.Skipped, targetMissing);
                continue;
            }

            if (!users.TryGetValue(row.UserId, out var userId))
            {
                counts.Add(LegacyRowOutcome.Skipped, "UserNotImported");
                continue;
            }

            if (source.ToUtc(row.VisitedOn) is not { } visitedOn)
            {
                counts.Add(LegacyRowOutcome.Skipped, "NoDate");
                continue;
            }

            var key = (userId, targetId);
            if (latest.TryGetValue(key, out var seen))
            {
                counts.Add(LegacyRowOutcome.Skipped, "Duplicate");
                if (visitedOn <= seen)
                {
                    continue;
                }
            }

            latest[key] = visitedOn;
        }

        return latest;
    }

    // A batch's visit counts, added to the run once (the run's counts are JSON, rewritten on every Count).
    private sealed class VisitCounts
    {
        private readonly Dictionary<(LegacyRowOutcome Outcome, string? Reason), int> _counts = [];

        public void Add(LegacyRowOutcome outcome, string? reason = null) => _counts[(outcome, reason)] = _counts.GetValueOrDefault((outcome, reason)) + 1;

        public void WriteTo(LegacyImportRun run, string kind)
        {
            foreach (var ((outcome, reason), count) in _counts)
            {
                run.Count(kind, outcome, reason, count);
            }
        }
    }

    // A File (FILES1) never has a blob here: its row waits as NotChecked for the check pass.
    private sealed record ImageWork(LegacyTreeNode Node, Guid DocumentId, string? ContentType, string FileName, StoredBlob? Blob, string? OriginalProblem, string? Description = null, string? Title = null, string? Magnification = null)
    {
        public bool IsFile => Node.Placement == LegacyPlacement.File;

        public string Kind => IsFile ? "File" : "Image";
    }

    private async Task ImagesAsync(Guid runId, Dictionary<int, LegacyTreeNode> nodes, CancellationToken ct)
    {
        var current = await ReadRunAsync(runId, ct);
        var pending = nodes.Values.Where(n => n.Placement is LegacyPlacement.Image or LegacyPlacement.File && n.Row.Id > current.Cursor).OrderBy(n => n.Row.Id).ToList();
        var imageTotal = nodes.Values.Count(n => n.Placement is LegacyPlacement.Image or LegacyPlacement.File);
        var imageDone = imageTotal - pending.Count;
        phaseProgress.Report(LegacyImportPhase.Images, imageDone, imageTotal);
        foreach (var chunk in pending.Chunk(sizes.Images))
        {
            var payloads = await source.ReadPayloadsAsync(chunk.Select(n => n.Row.Id).ToList(), ct);
            var (caseIds, existing, removed) = await ReadImageTargetsAsync(chunk, ct);
            var work = new List<ImageWork>();
            var problems = new List<LegacyProblem>();
            foreach (var node in chunk)
            {
                if (node.Placement == LegacyPlacement.File)
                {
                    var legacyFile = LegacyContentMapping.FileOf(node.Row.Id, Fields(payloads, node.Row.Id, problems), problems);
                    work.Add(new ImageWork(node, existing.GetValueOrDefault(node.Row.Id)?.Id ?? Guid.CreateVersion7(), legacyFile.ContentType, legacyFile.OriginalFileName, null, null, legacyFile.Description));
                    continue;
                }

                var data = Fields(payloads, node.Row.Id, problems);
                var fields = LegacyContentMapping.ImageOf(data);
                var (title, description) = LegacyContentMapping.CaptionOf(node.Row.Id, data, problems);
                var magnification = LegacyContentMapping.MagnificationOf(node.Row.Id, data, problems);
                var fileName = LegacyContentMapping.OriginalFileNameOf(node.Row.Id, fields);
                var known = existing.GetValueOrDefault(node.Row.Id);
                var documentId = known?.Id ?? Guid.CreateVersion7();
                // A row brought back after a removal here waits as NotChecked for the check pass, like any imported placeholder.
                var needsOriginal = fields.ContentType is not null && caseIds.ContainsKey(node.Case!.Value) && known is not { HasOriginal: true }
                    && (known is not null || !removed.Contains(node.Row.Id));
                var (blob, problem) = needsOriginal
                    ? await CopyOriginalAsync(node.Row.Id, fields, caseIds[node.Case!.Value], documentId, fileName, ct)
                    : (null, null);
                work.Add(new ImageWork(node, documentId, fields.ContentType, fileName, blob, problem, description, title, magnification));
            }

            await BatchAsync(runId, async (db, run, now) => await WriteImagesAsync(db, run, now, work, problems, ct), ct);
            imageDone += chunk.Length;
            phaseProgress.Report(LegacyImportPhase.Images, imageDone, imageTotal);
        }

        await BatchAsync(runId, (db, run, now) =>
        {
            run.Advance(LegacyImportPhase.Comments);
            Log(db, run, now, Summary(run, "Image", "Original", "File", "Caption", "Magnification"));
            return Task.CompletedTask;
        }, ct);
    }

    private sealed record KnownImage(Guid Id, bool HasOriginal);

    private async Task<(Dictionary<int, Guid> CaseIds, Dictionary<int, KnownImage> Existing, HashSet<int> Removed)> ReadImageTargetsAsync(LegacyTreeNode[] chunk, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var legacyCases = chunk.Select(n => n.Case).Distinct().ToList();
        var caseIds = await db.Cases.AsNoTracking().Where(c => legacyCases.Contains(c.LegacyId)).ToDictionaryAsync(c => c.LegacyId!.Value, c => c.Id, ct);
        var legacyIds = chunk.Select(n => (int?)n.Row.Id).ToList();
        var existing = await db.CaseDocuments.AsNoTracking()
            .Where(d => legacyIds.Contains(d.LegacyId))
            .Select(d => new { LegacyId = d.LegacyId!.Value, d.Id, HasOriginal = db.CaseImages.Any(i => i.Id == d.Id && (i.ContentHash != null || i.ImportStatus == LegacyImageStatus.OnShare || i.ImportStatus == LegacyImageStatus.Moved)) })
            .ToDictionaryAsync(d => d.LegacyId, d => new KnownImage(d.Id, d.HasOriginal), ct);
        var removed = await RemovedContentAsync(db, LegacyRemovalKind.Document, chunk.Select(n => n.Row.Id).ToList(), ct);
        return (caseIds, existing, removed.Keys.ToHashSet());
    }

    // Before any transaction: the original is copied into the primary store under the image's own key. Missing, not
    // configured, unreadable, over the cap or over the time limit: no blob, the row serves the placeholder until a
    // later run fills it in. A failure to write the copy is not the source's fault and fails the attempt (fix 4).
    private async Task<(StoredBlob? Blob, string? Problem)> CopyOriginalAsync(int legacyId, LegacyImageFields fields, Guid caseId, Guid documentId, string fileName, CancellationToken ct)
    {
        if (!images.IsConfigured)
        {
            return (null, "SourceNotConfigured");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limits.Timeout);
        try
        {
            Stream? content;
            try
            {
                content = await images.OpenAsync(new LegacyImageKey(legacyId, fields.FileName, fields.OriginalName), timeout.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new LegacySourceReadException(ex);
            }

            if (content is null)
            {
                return (null, "Missing");
            }

            await using var limited = new LegacySourceStream(content, limits.MaxBytes);

            // STORE3: into the profile of the case's community (the server default when it has none), placed by the live case; the profile the store returns is what the row records.
            var home = await HomeOfCaseAsync(caseId, fileName, ct);
            return (await blobs.WriteAsync(home?.Home.StorageProfile, CaseImage.BlobKeyFor(caseId, documentId), home?.Placement, limited, timeout.Token), null);
        }
        catch (LegacyOriginalTooLargeException)
        {
            return (null, LegacyImportReasons.TooLarge);
        }
        catch (LegacySourceReadException ex)
        {
            logger.LogWarning("Legacy image {LegacyId} could not be read ({ExceptionType})", legacyId, ex.SourceType);
            return (null, $"Unreadable:{ex.SourceType}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, LegacyImportReasons.Timeout);
        }
    }

    private async Task<(GroupHome Home, BlobPlacement Placement)?> HomeOfCaseAsync(Guid caseId, string fileName, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await BlobPlacements.ForCaseAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), caseId, fileName, ct);
    }

    private async Task WriteImagesAsync(AppDbContext db, LegacyImportRun run, DateTimeOffset now, List<ImageWork> work, List<LegacyProblem> problems, CancellationToken ct)
    {
        var legacyCases = work.Select(w => w.Node.Case).Distinct().ToList();
        var caseIds = await db.Cases.Where(c => legacyCases.Contains(c.LegacyId)).ToDictionaryAsync(c => c.LegacyId!.Value, c => c.Id, ct);
        var imageIds = work.Select(w => w.Node.Row.Id).ToList();
        await LockAsync(db, "case_documents", imageIds, ct);
        // Without the root images' null parents: a null would match every document made in iPath.
        var legacyIds = imageIds.Concat(work.Select(w => w.Node.Parent).OfType<int>()).Distinct().Select(i => (int?)i).ToList();
        var documents = await db.CaseDocuments.Where(d => legacyIds.Contains(d.LegacyId)).ToDictionaryAsync(d => d.LegacyId!.Value, ct);
        var documentIds = documents.Values.Select(d => d.Id).ToList();
        var files = await db.CaseImages.Where(i => documentIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var removed = await RemovedContentAsync(db, LegacyRemovalKind.Document, imageIds, ct);
        foreach (var item in work)
        {
            var id = item.Node.Row.Id;
            if (item.ContentType is null)
            {
                run.Count(item.Kind, LegacyRowOutcome.Skipped, "UnsupportedType");
                LogId(db, run, now, "UnsupportedType", $"Image {id} skipped: not an image type iPath serves.");
                continue;
            }

            if (!caseIds.TryGetValue(item.Node.Case!.Value, out var caseId))
            {
                run.Count(item.Kind, LegacyRowOutcome.Skipped, "CaseNotImported");
                continue;
            }

            if (documents.TryGetValue(id, out var document) && files.TryGetValue(document.Id, out var file))
            {
                var reordered = document.SortOrder != item.Node.SortOrder;
                if (reordered)
                {
                    document.Reorder(item.Node.SortOrder);
                }

                // A File's title and description, an Image's caption: content, legacy wins (a File's title is empty there). The stain stays.
                var caption = CaptionReimport.Unchanged;
                if (item.IsFile)
                {
                    var edited = document.EditStoredFile(null, item.Description, keepStain: true);
                    if (edited.IsFailure)
                    {
                        Invalid(db, run, now, item.Kind, id, edited.Error);
                        continue;
                    }

                    caption = edited.Value.Count > 0 ? CaptionReimport.Overwritten : CaptionReimport.Unchanged;
                }
                else
                {
                    var hadCaption = document.Title is not null || document.Description is not null;
                    var edited = document.ReimportCaption(item.Title, item.Description, item.Magnification);
                    if (edited.IsFailure)
                    {
                        Invalid(db, run, now, item.Kind, id, edited.Error);
                        continue;
                    }

                    caption = edited.Value;
                    CountCaption(run, item, isNew: false, caption, cleared: hadCaption && item.Title is null && item.Description is null);
                }

                var editedHere = caption == CaptionReimport.Overwritten;
                if (file.HasOriginal || item.Blob is null)
                {
                    if (editedHere)
                    {
                        run.Count(item.Kind, LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere);
                        rows.Note(item.Kind, id, LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere);
                        LogId(db, run, now, $"{item.Kind}{LegacyImportReasons.ChangedHere}", $"{item.Kind} {id} overwritten: differs from the old iPath.");
                    }
                    else
                    {
                        run.Count(item.Kind, reordered || caption == CaptionReimport.Filled ? LegacyRowOutcome.Updated : LegacyRowOutcome.Unchanged);
                        if (reordered || caption == CaptionReimport.Filled)
                        {
                            rows.Note(item.Kind, id, LegacyRowOutcome.Updated);
                        }
                    }

                    CountOriginal(db, run, now, id, item, attached: false);
                    continue;
                }

                var attached = file.AttachOriginal(item.Blob.Size, item.Blob.StorageProfileId, item.Blob.Sha256);
                if (attached.IsFailure)
                {
                    Invalid(db, run, now, item.Kind, id, attached.Error);
                    continue;
                }

                run.Count(item.Kind, LegacyRowOutcome.Updated);
                rows.Note(item.Kind, id, LegacyRowOutcome.Updated);
                CountOriginal(db, run, now, id, item, attached: true);
                continue;
            }

            CaseDocument? parent = null;
            if (item.Node.Parent is { } parentId && !documents.TryGetValue(parentId, out parent))
            {
                run.Count(item.Kind, LegacyRowOutcome.Skipped, "FolderNotImported");
                continue;
            }

            var created = CaseDocument.StoredFile(item.IsFile ? CaseDocumentKind.File : CaseDocumentKind.Image, item.DocumentId, caseId, parent, item.Node.SortOrder, id);
            if (created.IsFailure)
            {
                Invalid(db, run, now, item.Kind, id, created.Error);
                continue;
            }

            // A row brought back never gets a copied original (the removal can have come after the copy was made): it waits as NotChecked.
            var restored = removed.ContainsKey(id);
            var key = CaseImage.BlobKeyFor(caseId, created.Value.Id);
            var image = item switch
            {
                { IsFile: true } => CaseImage.CreateFileWithoutOriginal(created.Value.Id, caseId, item.FileName, item.ContentType, blobs.DefaultProfileId, key),
                { Blob: { } blob } when !restored => CaseImage.Create(created.Value.Id, caseId, item.FileName, item.ContentType, blob.Size, blob.StorageProfileId, key, blob.Sha256),
                _ => CaseImage.CreateWithoutOriginal(created.Value.Id, caseId, item.FileName, item.ContentType, blobs.DefaultProfileId, key),
            };
            if (image.IsSuccess && item.IsFile && created.Value.EditStoredFile(null, item.Description) is { IsFailure: true } described)
            {
                Invalid(db, run, now, item.Kind, id, described.Error);
                continue;
            }

            if (image.IsSuccess && !item.IsFile && created.Value.ReimportCaption(item.Title, item.Description, item.Magnification) is { IsFailure: true } captioned)
            {
                Invalid(db, run, now, item.Kind, id, captioned.Error);
                continue;
            }

            if (image.IsFailure)
            {
                Invalid(db, run, now, item.Kind, id, image.Error);
                continue;
            }

            db.CaseDocuments.Add(created.Value);
            db.CaseImages.Add(image.Value);
            documents[id] = created.Value;
            CountCreated(db, run, now, item.Kind, id, caseId, removed);
            if (!item.IsFile)
            {
                CountCaption(run, item, isNew: true, CaptionReimport.Filled, cleared: false);
            }

            CountOriginal(db, run, now, id, item, attached: item.Blob is not null && !restored);
        }

        CountProblems(run, problems);
        run.Progress(work[^1].Node.Row.Id);
    }

    // Counts only: per image with a caption its target field; a caption the old iPath dropped counts as Cleared.
    private static void CountCaption(LegacyImportRun run, ImageWork item, bool isNew, CaptionReimport change, bool cleared)
    {
        var outcome = isNew ? LegacyRowOutcome.Imported : change == CaptionReimport.Unchanged ? LegacyRowOutcome.Unchanged : LegacyRowOutcome.Updated;
        if (item.Title is not null)
        {
            run.Count("Caption", outcome, "Title");
        }

        if (item.Description is not null)
        {
            run.Count("Caption", outcome, "Description");
        }

        if (item.Title is null && item.Description is null && cleared)
        {
            run.Count("Caption", LegacyRowOutcome.Updated, "Cleared");
        }

        if (item.Magnification is not null)
        {
            run.Count("Magnification", outcome);
        }
    }

    private void CountOriginal(AppDbContext db, LegacyImportRun run, DateTimeOffset now, int legacyId, ImageWork item, bool attached)
    {
        if (attached)
        {
            var oversized = item.Blob!.Size > MagickSetup.MaxOriginalBytes;
            run.Count("Original", LegacyRowOutcome.Imported, oversized ? "Oversized" : null);
            if (oversized)
            {
                LogId(db, run, now, "Oversized", $"Image {legacyId}: original larger than {MagickSetup.MaxOriginalBytes} bytes; thumbnails show the placeholder.");
            }
        }
        else if (item.OriginalProblem is { } problem)
        {
            var parts = problem.Split(':');
            var reason = parts[0];
            run.Count("Original", LegacyRowOutcome.Skipped, reason);
            var what = reason switch
            {
                "Missing" => "missing",
                LegacyImportReasons.TooLarge => $"larger than {limits.MaxBytes} bytes",
                LegacyImportReasons.Timeout => $"not copied within {limits.Timeout}",
                _ => $"unreadable ({parts.ElementAtOrDefault(1)})",
            };
            if (reason != "SourceNotConfigured")
            {
                LogId(db, run, now, reason, $"Image {legacyId}: original {what}; placeholder served.");
            }
        }
    }

    // One short transaction: the work's reads, its writes and the run's progress commit together. The run's version
    // makes an overlapping attempt fail here instead of writing over another attempt's progress.
    // A batch that was open too long for the sync overlap (the guard below) or waited too long in Postgres (lock_timeout 55P03, statement_timeout 57014)
    // is rolled back and run once more in a new scope, i.e. with a fresh stamp; a second failure propagates. Nothing is ever committed with the old stamp.
    private async Task BatchAsync(Guid runId, Func<AppDbContext, LegacyImportRun, DateTimeOffset, Task> work, CancellationToken ct)
    {
        try
        {
            await BatchOnceAsync(runId, work, ct);
        }
        catch (Exception ex) when (IsSlowBatch(ex) && !ct.IsCancellationRequested)
        {
            logger.LogWarning("A legacy import batch of run {RunId} was too slow ({ExceptionType}); it is rolled back and run once more", runId, ex.GetType().Name);
            await BatchOnceAsync(runId, work, ct);
        }
    }

    private static bool IsSlowBatch(Exception ex) =>
        ex is StampTooOldException || ex.InnerException is not null && IsSlowBatch(ex.InnerException) || ex is Npgsql.PostgresException { SqlState: "55P03" or "57014" };

    private sealed class StampTooOldException(TimeSpan elapsed)
        : JobException($"A batch was open {(int)elapsed.TotalSeconds} s, longer than the phone sync overlap allows; nothing was saved.");

    private async Task BatchOnceAsync(Guid runId, Func<AppDbContext, LegacyImportRun, DateTimeOffset, Task> work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        LegacyImportPhase phase;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.RecordsLegacyRemovals = false;
            var now = scope.ServiceProvider.GetRequiredService<IOperationClock>().UtcNow;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '30s'; SET LOCAL statement_timeout = '120s'", ct);
            }

            var run = await db.LegacyImportRuns.SingleAsync(r => r.Id == runId, ct);
            if (run.Version != _version)
            {
                throw new JobException("The run was changed by another attempt.");
            }

            phase = run.Phase;
            await work(db, run, now);
            run.NextVersion();
            if (hooks.BeforeSave is { } before)
            {
                await before(phase, ct);
            }

            await db.SaveChangesAsync(ct);
            var elapsed = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() - now;
            if (elapsed > MaxStampToCommit)
            {
                throw new StampTooOldException(elapsed);
            }

            await transaction.CommitAsync(ct);
            _version = run.Version;
        }

        if (hooks.AfterBatch is { } after)
        {
            await after(phase, ct);
        }
    }

    // Postgres: the batch's legacy-keyed rows are locked before they are read, so a user's change waits for the batch
    // and is never overwritten by it (fix 6). Sqlite has one writer, and the batch's transaction holds it.
    private static async Task LockAsync(AppDbContext db, string table, IReadOnlyCollection<int> legacyIds, CancellationToken ct)
    {
        if (legacyIds.Count > 0 && db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlRawAsync(LockStatements[table], [legacyIds.ToArray()], ct);
        }
    }

    // The legacy ids among these that are rows in iPath, read before the batches so a batch is opened only for them.
    private async Task<List<int>> ExistingAsync(List<int> legacyIds, Func<AppDbContext, List<int?>, IQueryable<int>> query, CancellationToken ct)
    {
        var found = new List<int>();
        if (legacyIds.Count == 0)
        {
            return found;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var chunk in legacyIds.Chunk(1000))
        {
            found.AddRange(await query(db, chunk.Select(i => (int?)i).ToList()).ToListAsync(ct));
        }

        return found;
    }

    // The tracked removal rows: the batch deletes the row of what it brings back (OW1), which keeps the unique index free for a later removal.
    private static async Task<Dictionary<int, LegacyRemoval>> RemovedContentAsync(AppDbContext db, LegacyRemovalKind kind, IReadOnlyCollection<int> legacyIds, CancellationToken ct)
    {
        if (legacyIds.Count == 0)
        {
            return [];
        }

        var ids = legacyIds.ToList();
        return await db.LegacyRemovals.Where(r => r.Kind == kind && r.LegacyGroupId == 0 && ids.Contains(r.LegacyId)).ToDictionaryAsync(r => r.LegacyId, ct);
    }

    private async Task<LegacyImportRun> ReadRunAsync(Guid runId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().LegacyImportRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
    }

    // Legacy user id → account, through the legacy login the user import (A4) wrote.
    private static async Task<Dictionary<int, Guid>> UsersAsync(AppDbContext db, IEnumerable<int> legacyUserIds, CancellationToken ct)
    {
        var keys = legacyUserIds.Distinct().Select(id => id.ToString(CultureInfo.InvariantCulture)).ToList();
        var logins = await db.UserLogins.AsNoTracking()
            .Where(l => l.LoginProvider == LoginProviders.Legacy && keys.Contains(l.ProviderKey))
            .Select(l => new { l.ProviderKey, l.UserId })
            .ToListAsync(ct);
        return logins.ToDictionary(l => int.Parse(l.ProviderKey, CultureInfo.InvariantCulture), l => l.UserId);
    }

    private static Dictionary<string, string> Fields(Dictionary<int, LegacyPayload> payloads, int id, List<LegacyProblem> problems) =>
        payloads.TryGetValue(id, out var payload) ? LegacyContentMapping.Fields(id, payload.Data, problems) : [];

    private static void CountProblems(LegacyImportRun run, List<LegacyProblem> problems)
    {
        foreach (var group in problems.GroupBy(p => $"{p.Field}:{p.Kind}"))
        {
            run.Count("Problem", LegacyRowOutcome.Skipped, group.Key, group.Count());
        }
    }

    // Fix 8: a row the domain refuses is skipped and counted with its error code, so one bad row never blocks a group.
    private void Invalid(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string kind, int legacyId, Error error)
    {
        run.Count(kind, LegacyRowOutcome.Skipped, LegacyImportReasons.Invalid);
        LogId(db, run, now, LegacyImportReasons.Invalid, $"{kind} {legacyId} skipped: invalid ({error.Code}).");
    }

    // OW1: a document row made again: new, or brought back after it was removed in iPath (its removal row goes).
    private void CountCreated(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string kind, int legacyId, Guid caseId, Dictionary<int, LegacyRemoval> removed)
    {
        if (removed.Remove(legacyId, out var removal))
        {
            db.LegacyRemovals.Remove(removal);
            CountRestored(db, run, now, kind, legacyId, caseId);
        }
        else
        {
            run.Count(kind, LegacyRowOutcome.Imported);
            rows.Note(kind, legacyId, LegacyRowOutcome.Imported);
        }
    }

    // OW1: the counts and the per-id log lines (ids only) of a reimported row; a row edited here that legacy overwrites is ChangedHere.
    private void CountReimport(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string kind, int legacyId, Guid caseId, ReimportChange change, bool editedHere)
    {
        switch (change)
        {
            case ReimportChange.Restored:
                CountRestored(db, run, now, kind, legacyId, caseId);
                break;
            case ReimportChange.Updated when editedHere:
                run.Count(kind, LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere);
                rows.Note(kind, legacyId, LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere);
                LogId(db, run, now, $"{kind}{LegacyImportReasons.ChangedHere}", $"{kind} {legacyId} overwritten: changed in iPath since the last import.");
                break;
            case ReimportChange.Updated:
                run.Count(kind, LegacyRowOutcome.Updated);
                rows.Note(kind, legacyId, LegacyRowOutcome.Updated);
                break;
            default:
                run.Count(kind, LegacyRowOutcome.Unchanged);
                break;
        }
    }

    // OW1: removed in iPath since an earlier run, and the old system still has it: it is back.
    private void CountRestored(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string kind, int legacyId, Guid caseId)
    {
        run.Count(kind, LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere);
        rows.Note(kind, legacyId, LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere);
        db.Record(new LegacyContentRestored(run.Id, caseId, kind, legacyId, now));
        LogId(db, run, now, $"{kind}{LegacyImportReasons.RemovedHere}", $"{kind} {legacyId} restored: removed in iPath, still in the old iPath.");
    }

    private void Log(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string text)
    {
        db.LegacyImportLogLines.Add(new LegacyImportLogLine(Guid.CreateVersion7(now), run.Id, now, text));
        logger.LogInformation("Legacy group import {RunId}: {Line}", run.Id, text);
    }

    private void LogId(AppDbContext db, LegacyImportRun run, DateTimeOffset now, string reason, string text)
    {
        var lines = _idLines.GetValueOrDefault(reason);
        _idLines[reason] = lines + 1;
        if (lines < IdLinesPerReason || reason.EndsWith(LegacyImportReasons.ChangedHere, StringComparison.Ordinal) || reason.EndsWith(LegacyImportReasons.RemovedHere, StringComparison.Ordinal))
        {
            Log(db, run, now, text);
        }
        else if (lines == IdLinesPerReason)
        {
            Log(db, run, now, $"More {reason} lines in this attempt are counted only.");
        }
    }

    private static string Summary(LegacyImportRun run, params string[] kinds)
    {
        var text = new StringBuilder();
        foreach (var count in run.Counts().Where(c => kinds.Contains(c.Kind)))
        {
            text.Append(CultureInfo.InvariantCulture, $"{count.Kind} {count.Outcome}{(count.Reason is null ? string.Empty : $" ({count.Reason})")}: {count.Count}; ");
        }

        return text.Length == 0 ? $"{string.Join(", ", kinds)}: none." : text.ToString().TrimEnd(' ', ';') + ".";
    }

    private static async Task<Community> NewCommunityAsync(AppDbContext db, string? name, string? description, int legacyId, DateTimeOffset now, CancellationToken ct)
    {
        var candidate = await FreeCommunityNameAsync(db, name, legacyId, null, ct);
        var slug = await FreeSlugAsync(db, Slug(candidate) ?? $"legacy-{legacyId}", $"legacy-{legacyId}", ct);
        var trimmed = description is null ? null : TextLimit.Cut(description, Community.DescriptionMaxLength);
        var created = Community.Import(Guid.CreateVersion7(now), new CommunityValues(candidate, trimmed, slug, null, false), legacyId, now);
        return created.IsSuccess ? created.Value : throw new PermanentJobException($"Community {legacyId} cannot be imported ({created.Error.Code}).");
    }

    // A community name that is valid and free (excluding the community itself): the legacy name, else with the legacy id
    // appended, else "Community {id}". Stored as Community.Validate stores it, so a re-import compares like with like.
    private static async Task<string> FreeCommunityNameAsync(AppDbContext db, string? name, int legacyId, Guid? self, CancellationToken ct)
    {
        var clean = name?.Normalize(NormalizationForm.FormC).Trim();
        var candidate = clean is { Length: >= Community.NameMinLength } ? Truncate(clean, Community.NameMaxLength) : $"Community {legacyId}";
        bool Taken(string value)
        {
            var normalized = Community.Normalize(value);
            return db.Communities.Local.Any(c => c.NormalizedName == normalized && c.Id != self);
        }

        var normalizedCandidate = Community.Normalize(candidate);
        if (Taken(candidate) || await db.Communities.AnyAsync(c => c.NormalizedName == normalizedCandidate && c.Id != self, ct))
        {
            candidate = $"{Truncate(candidate, Community.NameMaxLength - 12)} ({legacyId})";
        }

        return candidate;
    }

    private static async Task<string> FreeSlugAsync(AppDbContext db, string slug, string fallback, CancellationToken ct)
    {
        foreach (var candidate in new[] { slug, fallback, $"{fallback}-{Guid.NewGuid():N}"[..Math.Min(Community.SlugMaxLength, fallback.Length + 9)] })
        {
            if (!await db.Communities.AnyAsync(c => c.Slug == candidate, ct) && db.Communities.Local.All(c => c.Slug != candidate))
            {
                return candidate;
            }
        }

        throw new JobException("No free community address.");
    }

    // A group name that is valid and free in the community (excluding the group itself): the legacy name, else with the
    // legacy id appended, else "Group {id}".
    private static async Task<string> FreeGroupNameAsync(AppDbContext db, Guid communityId, string? name, int legacyId, Guid? self, CancellationToken ct)
    {
        var fallback = $"Group {legacyId}";
        var valid = Group.ValidName(name).IsSuccess ? Group.ValidName(name).Value : fallback;
        foreach (var candidate in new[] { valid, $"{Truncate(valid, Group.NameMaxLength - 12)} ({legacyId})", fallback })
        {
            var normalized = Group.Normalize(candidate);
            if (!await db.Groups.AnyAsync(g => g.CommunityId == communityId && g.NormalizedName == normalized && g.Id != self, ct))
            {
                return candidate;
            }
        }

        throw new JobException("No free group name.");
    }

    // Lower-case ASCII letters, digits and single dashes; null when nothing usable is left.
    private static string? Slug(string name)
    {
        var folded = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            folded.Append(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? c : '-');
        }

        var slug = string.Join('-', folded.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        slug = Truncate(slug, Community.SlugMaxLength).Trim('-');
        return slug.Length >= Community.SlugMinLength ? slug : null;
    }

    private static string Truncate(string value, int max) => TextLimit.Cut(value, max).TrimEnd();
}

public sealed record LegacyImportBatchSizes(int Members, int Cases, int Images)
{
    public static LegacyImportBatchSizes Default { get; } = new(500, 100, 50);
}
