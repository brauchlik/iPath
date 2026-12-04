using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Devices;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Application.UploadSessions;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.UploadLinks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.UploadLinks;

public sealed record UploadLinkPerson(Guid Id, string? DisplayName);

// One active link in the case page's list: never the ticket or its hash. Mine: the caller made it.
public sealed record UploadLinkDto(Guid Id, string DisplayPrefix, DateTimeOffset CreatedOn, DateTimeOffset ExpiresOn, DateTimeOffset? LastUsedOn, UploadLinkPerson CreatedBy, bool Mine);

// Ticket and Url: shown once, here only (the table holds the hash); the answer is "no-store". PrintMembers is off so a logged or traced value never holds the ticket.
public sealed record UploadLinkCreatedDto(Guid Id, string Ticket, string Url, DateTimeOffset ExpiresOn)
{
    private bool PrintMembers(System.Text.StringBuilder builder) => false;
}

// What the converter may learn about the case behind its link: its id (the link is bound to that one case; the converter opens the case in the browser with it), when it was created and by whom (the owner's display name),
// and, by the maintainer's decision of 4 Dec 2026 (UPLOAD2, reversing the earlier "never the title"), the case's title and its group's name, so the user can tell the cases apart. Never the description or any other case text.
// A title can identify a patient in real use: the creator is told in the link dialog that whoever holds the link sees it; the link is short-lived, revocable and acts for one case only (ADR 0004).
// CaseTitle: the stored title cut at 200 characters, null when the case has none yet. SlideUploadEnabled (WSI1): Slide Scan upload is on for the case's group right now, so the converter can say it before the first chunk; a link that is
// refused later gets 403 Slides.NotEnabled.
// CaseRef (UPLOAD2): a short stable reference derived from the case id alone, so a converter with several open cases can tell two cases of one day apart ("case of 4 Dec #1a2b3c4d"). It is the LAST 8 hex characters of the id:
// case ids are UUIDv7, whose first 12 hex digits are a millisecond timestamp, so the first 8 digits only change about every 65 seconds (cases made in the same minute share them); the last 8 come from random bits. Not a secret.
public sealed record UploadLinkSelfDto(Guid CaseId, DateTimeOffset CaseCreatedOn, string? OwnerName, DateTimeOffset ExpiresOn, bool CanUpload, bool SlideUploadEnabled, string CaseRef, string? CaseTitle, string? GroupName)
{
    // The title and the group name are case content: a logged or traced answer prints none of it.
    private bool PrintMembers(System.Text.StringBuilder builder) => false;

    public static string RefOf(Guid caseId) => caseId.ToString("N")[^8..];

    public static string? TitleOf(string? title)
    {
        var trimmed = title?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > Case.TitleMaxLength ? trimmed[..Case.TitleMaxLength] : trimmed;
    }
}

// G3 (the slide converter plan (project archive) section 5.4): what a client can ask before a long upload. null: no such limit. BytesLeftToday: of the account's daily quota (counted since the server started);
// StoredBytesLeft: of its stored-bytes quota. ChunkBytes: the chunk size the resumable upload uses (UPRES1, Files:UploadChunkBytes; a client never hard-codes it). No case or group data.
public sealed record UploadLimitsDto(long MaxFileBytes, int MaxFilesPerCase, int MaxConcurrentUploads, long? BytesLeftToday, long? StoredBytesLeft, long ChunkBytes);

// For the people who may upload to the case (the creator or an editor): a new link. The ticket is 256 random bits, only its hash is stored.
public sealed record CreateUploadLink(Guid CaseId);

public static class CreateUploadLinkHandler
{
    public static async Task<Result<UploadLinkCreatedDto, Error>> Handle(
        CreateUploadLink command,
        IAuthorizer authorizer,
        IAppDbContext db,
        UploadLinkSettings settings,
        AccountSettings account,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var access = await UploadLinkAccess.CheckAsync(db, actor.Value, command.CaseId, ct);
        if (access.IsFailure)
        {
            return access.Error;
        }

        // WSI1: a link only ever uploads slides; none is made while Slide Scan upload is off for the case's group.
        if (!await SlideScanSetting.IsOnAsync(db, access.Value.GroupId, ct))
        {
            return SlideScanErrors.NotEnabled;
        }

        var now = clock.UtcNow;
        var active = await db.UploadLinks.AsNoTracking().CountAsync(l => l.CaseId == command.CaseId && l.RevokedOn == null && l.ExpiresOn > now, ct);
        if (active >= UploadLink.MaxActivePerCase)
        {
            return UploadLinkErrors.LimitReached(UploadLink.MaxActivePerCase);
        }

        var (ticket, hash) = BearerTokens.Generate(UploadLinkFormat.Prefix);
        var link = UploadLink.Create(Guid.CreateVersion7(), command.CaseId, actor.Value.UserId, hash, ticket[..UploadLinkFormat.DisplayPrefixLength], now, now + settings.Lifetime);
        db.UploadLinks.Add(link);
        return new UploadLinkCreatedDto(link.Id, ticket, account.UploadLinkAddress(ticket), link.ExpiresOn);
    }
}

// The case's active links (not revoked, not expired), for the people who may upload to it.
public sealed record ListUploadLinks(Guid CaseId) : IQuery<Result<IReadOnlyList<UploadLinkDto>, Error>>;

public static class ListUploadLinksHandler
{
    public static async Task<Result<IReadOnlyList<UploadLinkDto>, Error>> Handle(
        ListUploadLinks query,
        IAuthorizer authorizer,
        IAppDbContext db,
        UserManager<User> users,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var access = await UploadLinkAccess.CheckAsync(db, actor.Value, query.CaseId, ct);
        if (access.IsFailure)
        {
            return access.Error;
        }

        var now = clock.UtcNow;
        var links = await db.UploadLinks.AsNoTracking().Where(l => l.CaseId == query.CaseId && l.RevokedOn == null && l.ExpiresOn > now).ToListAsync(ct);
        var creatorIds = links.Select(l => l.CreatedById).Distinct().ToList();
        var accounts = await users.Users.AsNoTracking().Where(u => creatorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var profiles = await db.UserProfiles.AsNoTracking().Where(p => creatorIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        return links
            .OrderByDescending(l => l.CreatedOn)
            .Select(l => new UploadLinkDto(
                l.Id,
                l.DisplayPrefix,
                l.CreatedOn,
                l.ExpiresOn,
                l.LastUsedOn,
                new UploadLinkPerson(l.CreatedById, DisplayName(accounts.GetValueOrDefault(l.CreatedById), profiles.GetValueOrDefault(l.CreatedById))),
                l.CreatedById == actor.Value.UserId))
            .ToList();
    }

    internal static string? DisplayName(User? account, UserProfile? profile) =>
        PersonNames.FullName(profile?.FirstName, profile?.FamilyName) ?? PersonNames.ShownUserName(account?.UserName);
}

// The creator, or anyone who may upload to the case (its owner while a member, the group's moderators, the community's admins, a system admin), takes a link away. Revoking one that is revoked
// already changes nothing; a link of another case is not found.
public sealed record RevokeUploadLink(Guid CaseId, Guid LinkId);

public static class RevokeUploadLinkHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RevokeUploadLink command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var access = await UploadLinkAccess.CheckAsync(db, actor.Value, command.CaseId, ct);
        if (access.IsFailure)
        {
            return access.Error;
        }

        var link = await db.UploadLinks.SingleOrDefaultAsync(l => l.Id == command.LinkId && l.CaseId == command.CaseId, ct);
        if (link is null)
        {
            return UploadLinkErrors.NotFound;
        }

        link.Revoke(clock.UtcNow, actor.Value.UserId.ToString(), UploadLinkRevokeReasons.User);
        return Unit.Value;
    }
}

// A link's own identity read (the converter shows "Connected: case created on ... by ..."). The link and its case come from the principal, never from the request.
public sealed record GetUploadLinkSelf : IQuery<Result<UploadLinkSelfDto, Error>>;

public static class GetUploadLinkSelfHandler
{
    public static async Task<Result<UploadLinkSelfDto, Error>> Handle(
        GetUploadLinkSelf query,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IAppDbContext db,
        UserManager<User> users,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (currentUser.UploadLinkId is not { } linkId || currentUser.UploadLinkCaseId is not { } caseId
            || await db.UploadLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == linkId && l.CaseId == caseId && l.CreatedById == actor.Value.UserId, ct) is not { } link)
        {
            return UploadLinkErrors.Refused;
        }

        var access = await UploadLinkAccess.CheckAsync(db, actor.Value, caseId, ct);
        if (access.IsFailure)
        {
            return UploadLinkErrors.Refused;
        }

        var owner = await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == access.Value.OwnerId, ct);
        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == access.Value.OwnerId, ct);
        var groupName = await db.Groups.AsNoTracking().Where(g => g.Id == access.Value.GroupId).Select(g => g.Name).SingleOrDefaultAsync(ct);
        return new UploadLinkSelfDto(
            caseId,
            access.Value.EnteredOn,
            ListUploadLinksHandler.DisplayName(owner, profile),
            link.ExpiresOn,
            true,
            await SlideScanSetting.IsOnAsync(db, access.Value.GroupId, ct),
            UploadLinkSelfDto.RefOf(caseId),
            UploadLinkSelfDto.TitleOf(access.Value.Title),
            string.IsNullOrWhiteSpace(groupName) ? null : groupName);
    }
}

// G3: any signed-in account (cookie, API token with cases:read, upload link) may read the limits that apply to its own uploads.
public sealed record GetUploadLimits : IQuery<Result<UploadLimitsDto, Error>>;

public static class GetUploadLimitsHandler
{
    public static async Task<Result<UploadLimitsDto, Error>> Handle(
        GetUploadLimits query,
        IAuthorizer authorizer,
        IAppDbContext db,
        UploadLimits limits,
        UploadLedger ledger,
        UploadSessionSettings sessions,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        long? today = limits.MaxBytesPerUserPerDay > 0 ? Math.Max(0, limits.MaxBytesPerUserPerDay - ledger.Today(actor.Value.UserId)) : null;
        long? stored = limits.MaxStoredBytesPerUser > 0
            ? Math.Max(0, limits.MaxStoredBytesPerUser - await StoredBytes.OfUserAsync(db, actor.Value.UserId.ToString(), ct))
            : null;
        return new UploadLimitsDto(limits.MaxBytes, limits.MaxImagesPerCase, limits.MaxConcurrentPerUser, today, stored, sessions.ChunkBytes);
    }
}
