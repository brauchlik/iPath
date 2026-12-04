using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Rooms;

// The room's side that needs the database (CR1): may the owner present this case, what the room shows of it, and the files of the
// presented case. Membership, roles, limits and timeouts are RoomStore's (in memory, no database). All of these are queries: a room
// writes nothing to the database. Every read for a member starts at RoomStore.PresentedCase and RoomAccess, so a member reads the
// presented case and nothing else. The signed-in checks of the member routes (can act, terms) are RoomCallers' in Api, because a
// guest has no account to ask the authorizer about; the owner routes ask the authorizer here.
public sealed record StartRoom(Guid? CaseId, string? Stamp) : IQuery<Result<RoomJoined, Error>>
{
    public override string ToString() => nameof(StartRoom);
}

public sealed record JoinRoom(Guid RoomId, string? Token, RoomCaller Caller) : IQuery<Result<RoomJoined, Error>>
{
    public override string ToString() => nameof(JoinRoom);
}

public sealed record GetMyRooms : IQuery<Result<IReadOnlyList<MyRoomDto>, Error>>;

public sealed record CreateRoomInvite(Guid RoomId, string? Stamp) : IQuery<Result<RoomInviteDto, Error>>
{
    public override string ToString() => nameof(CreateRoomInvite);
}

public sealed record GetRoomCandidates(Guid RoomId, string? Stamp) : IQuery<Result<IReadOnlyList<RoomCandidateDto>, Error>>
{
    public override string ToString() => nameof(GetRoomCandidates);
}

public sealed record SwitchRoomCase(Guid RoomId, Guid? CaseId, string? Stamp) : IQuery<Result<Unit, Error>>
{
    public override string ToString() => nameof(SwitchRoomCase);
}

public sealed record CloseRoom(Guid RoomId, string? Stamp) : IQuery<Result<Unit, Error>>
{
    public override string ToString() => nameof(CloseRoom);
}

public sealed record GetRoomCaseView(Guid RoomId, RoomCaller Caller) : IQuery<Result<RoomCaseView, Error>>;

public sealed record GetRoomImage(Guid RoomId, RoomCaller Caller, Guid ImageId) : IQuery<Result<ImageFile, Error>>;

public sealed record GetRoomThumbnail(Guid RoomId, RoomCaller Caller, Guid ImageId, string? Size) : IQuery<Result<ImageFile, Error>>;

public sealed record GetRoomDzi(Guid RoomId, RoomCaller Caller, Guid FileId) : IQuery<Result<DziResponse, Error>>;

public sealed record GetRoomDziTile(Guid RoomId, RoomCaller Caller, Guid FileId, string? Level, string? Tile) : IQuery<Result<DziResponse, Error>>;

// The heartbeat's database checks (rule table E): an account that can no longer act, or whose session ended by a stamp change, leaves
// the rooms; an owner who can no longer present the case ends the presentation. From the RoomJanitor, not from a request.
public sealed record CheckRooms(IReadOnlyList<RoomCheck> Rooms) : IQuery<Result<Unit, Error>>;

internal static class RoomCases
{
    public const int CandidateCount = 50;
    public const int MaxComments = 500;

    // The types the room viewer shows from the original, as the normal image view does (gallery.ts); any other Image shows its thumbnail only.
    public static readonly IReadOnlySet<string> Displayable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/png", "image/gif", "image/webp" };

    public static async Task<(IReadOnlyList<RoomImageDto> Images, Guid? First)> ImagesOfAsync(IAppDbContext db, Guid caseId, CancellationToken ct)
    {
        var documents = await db.CaseDocuments.AsNoTracking().Where(d => d.CaseId == caseId).ToListAsync(ct);
        var files = await db.CaseImages.AsNoTracking().Where(i => i.CaseId == caseId).ToDictionaryAsync(i => i.Id, ct);
        var images = CaseDocumentTree.DepthFirst(documents)
            .Where(d => d.Kind is CaseDocumentKind.Image or CaseDocumentKind.Wsi && files.ContainsKey(d.Id))
            .Select(d => new RoomImageDto(d.Id, RoomImageModes.Of(d.Kind, files[d.Id].ContentType), d.Title, files[d.Id].ContentType, files[d.Id].HasServableOriginal))
            .ToList();
        return (images, images.FirstOrDefault(i => i.Available)?.Id);
    }

    public static async Task<string?> NameOfAsync(UserManager<User> users, IAppDbContext db, Guid userId, CancellationToken ct)
    {
        var people = await People.LoadAsync(users, db, [userId], ct);
        return people.GetValueOrDefault(userId)?.UserName;
    }

    public static Result<(Guid? CaseId, Guid GroupId), Error> OwnerView(RoomStore store, Guid roomId, RoomCaller caller) =>
        store.OwnerView(roomId, caller) is { } view
            ? view
            : store.MemberId(roomId, caller) is null ? RoomErrors.NotFound : RoomErrors.NotOwner;

    // The grant: a member of this live room, the room's presented case, and a file of that case of one of the kinds.
    public static async Task<StoredFile?> FindAsync(RoomStore store, IAppDbContext db, Guid roomId, RoomCaller caller, Guid fileId, IReadOnlyCollection<CaseDocumentKind> kinds, CancellationToken ct) =>
        store.PresentedCase(roomId, caller) is { } caseId
            ? await VisibleImages.FindAsync(db, RoomAccess.PresentedCase(db, caseId), fileId, kinds, ct)
            : null;
}

public static class StartRoomHandler
{
    public static async Task<Result<RoomJoined, Error>> Handle(StartRoom command, IAuthorizer authorizer, RoomStore store, IAppDbContext db, UserManager<User> users, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = command.CaseId is { } caseId
            ? await RoomAccess.PresentableBy(db, actor.Value).AsNoTracking().Where(c => c.Id == caseId).Select(c => new { c.Id, c.GroupId }).SingleOrDefaultAsync(ct)
            : null;
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var (images, first) = await RoomCases.ImagesOfAsync(db, found.Id, ct);
        return store.Create(actor.Value.UserId, command.Stamp, await RoomCases.NameOfAsync(users, db, actor.Value.UserId, ct), found.Id, found.GroupId, [.. images.Select(i => i.Id)], first);
    }
}

// Pinned in the authorizer convention test: the member routes are for guests as well; RoomCallers has asked the authorizer for an account.
public static class JoinRoomHandler
{
    public static async Task<Result<RoomJoined, Error>> Handle(JoinRoom command, RoomStore store, IAppDbContext db, UserManager<User> users, CancellationToken ct) =>
        store.Join(command.RoomId, command.Token, command.Caller, command.Caller.UserId is { } userId ? await RoomCases.NameOfAsync(users, db, userId, ct) : null);
}

public static class CloseRoomHandler
{
    public static async Task<Result<Unit, Error>> Handle(CloseRoom command, IAuthorizer authorizer, RoomStore store, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        return actor.IsFailure ? actor.Error : store.Close(command.RoomId, RoomCaller.User(actor.Value.UserId, command.Stamp));
    }
}

public static class GetMyRoomsHandler
{
    public static async Task<Result<IReadOnlyList<MyRoomDto>, Error>> Handle(GetMyRooms query, IAuthorizer authorizer, RoomStore store, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        return actor.IsFailure ? actor.Error : Result<IReadOnlyList<MyRoomDto>, Error>.Success(store.RoomsOf(actor.Value.UserId));
    }
}

// Only the owner invites. The link carries the token in the fragment, so it reaches no server log.
public static class CreateRoomInviteHandler
{
    public static async Task<Result<RoomInviteDto, Error>> Handle(CreateRoomInvite command, IAuthorizer authorizer, RoomStore store, AccountSettings settings, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var token = store.CreateInvite(command.RoomId, RoomCaller.User(actor.Value.UserId, command.Stamp));
        return token.IsFailure
            ? token.Error
            : new RoomInviteDto(new Uri(settings.PublicBaseUrl, $"rooms/join#room={command.RoomId}&token={token.Value}").ToString(), (int)store.Options.Timeout.TotalMinutes);
    }
}

// The owner's candidates: the group's latest Published cases he sees now.
public static class GetRoomCandidatesHandler
{
    public static async Task<Result<IReadOnlyList<RoomCandidateDto>, Error>> Handle(GetRoomCandidates query, IAuthorizer authorizer, RoomStore store, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var view = RoomCases.OwnerView(store, query.RoomId, RoomCaller.User(actor.Value.UserId, query.Stamp));
        if (view.IsFailure)
        {
            return view.Error;
        }

        var rows = await RoomAccess.PresentableBy(db, actor.Value).AsNoTracking()
            .Where(c => c.GroupId == view.Value.GroupId)
            .OrderByDescending(c => c.EnteredOn)
            .ThenByDescending(c => c.Id)
            .Take(RoomCases.CandidateCount)
            .Select(c => new RoomCandidateDto(c.Id, c.Title, c.PublishedOn))
            .ToListAsync(ct);
        return rows;
    }
}

public static class SwitchRoomCaseHandler
{
    public static async Task<Result<Unit, Error>> Handle(SwitchRoomCase command, IAuthorizer authorizer, RoomStore store, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var caller = RoomCaller.User(actor.Value.UserId, command.Stamp);
        var view = RoomCases.OwnerView(store, command.RoomId, caller);
        if (view.IsFailure)
        {
            return view.Error;
        }

        var found = command.CaseId is { } caseId
            ? await RoomAccess.PresentableBy(db, actor.Value).AsNoTracking().Where(c => c.Id == caseId && c.GroupId == view.Value.GroupId).Select(c => c.Id).SingleOrDefaultAsync(ct)
            : Guid.Empty;
        if (found == Guid.Empty)
        {
            return CaseErrors.NotFound;
        }

        var (images, first) = await RoomCases.ImagesOfAsync(db, found, ct);
        return store.Switch(command.RoomId, caller, found, [.. images.Select(i => i.Id)], first);
    }
}

// What the room shows of the presented case. Comments only for a case that is not blind, and then all of them: the room reveals
// nothing (rule K).
public static class GetRoomCaseViewHandler
{
    public static async Task<Result<RoomCaseView, Error>> Handle(GetRoomCaseView query, RoomStore store, IAppDbContext db, UserManager<User> users, IOperationClock clock, CancellationToken ct)
    {
        if (store.PresentedCase(query.RoomId, query.Caller) is not { } caseId)
        {
            return RoomErrors.NotFound;
        }

        var found = await RoomAccess.Presentable(db.Cases).AsNoTracking()
            .Where(c => c.Id == caseId)
            .Select(c => new { c.Title, Blind = c.CommentsHiddenUntilOwnComment })
            .SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return RoomErrors.NotFound;
        }

        var (images, _) = await RoomCases.ImagesOfAsync(db, caseId, ct);
        IReadOnlyList<RoomCommentDto>? comments = null;
        if (!found.Blind)
        {
            // CGRACE1: a guest is nobody's author: published comments only, never a draft.
            var rows = await ContentAccess.NotDrafts(db.Comments, Guid.Empty, clock.UtcNow).AsNoTracking()
                .Where(m => m.CaseId == caseId && m.RemovedOn == null)
                .OrderBy(m => m.PostedOn)
                .ThenBy(m => m.Id)
                .Take(RoomCases.MaxComments)
                .ToListAsync(ct);
            var people = await People.LoadAsync(users, db, rows.Select(m => m.AuthorId).Distinct().ToList(), ct);
            comments = rows.Select(m => new RoomCommentDto(m.Id, People.Of(people, m.AuthorId).UserName, m.Text, m.PostedOn, m.DocumentId)).ToList();
        }

        return new RoomCaseView(caseId, found.Title, images, comments);
    }
}

public static class GetRoomImageHandler
{
    public static async Task<Result<ImageFile, Error>> Handle(GetRoomImage query, RoomStore store, IAppDbContext db, IBlobStorage blobs, IImagePlaceholder placeholder, CancellationToken ct) =>
        await RoomCases.FindAsync(store, db, query.RoomId, query.Caller, query.ImageId, VisibleImages.Images, ct) is { } found && RoomCases.Displayable.Contains(found.File.ContentType)
            ? await ImageServing.OriginalAsync(found, blobs, placeholder, ct)
            : RoomErrors.NotFound;
}

public static class GetRoomThumbnailHandler
{
    public static async Task<Result<ImageFile, Error>> Handle(GetRoomThumbnail query, RoomStore store, IAppDbContext db, IThumbnails thumbnails, IImagePlaceholder placeholder, CancellationToken ct)
    {
        if (await RoomCases.FindAsync(store, db, query.RoomId, query.Caller, query.ImageId, VisibleImages.Thumbnailed, ct) is not { } found)
        {
            return RoomErrors.NotFound;
        }

        return ThumbnailSizes.Parse(query.Size) is { } size
            ? await ImageServing.ThumbnailAsync(found, size, thumbnails, placeholder, ct)
            : CaseErrors.UnknownThumbnailSize;
    }
}

public static class GetRoomDziHandler
{
    public static async Task<Result<DziResponse, Error>> Handle(GetRoomDzi query, RoomStore store, IAppDbContext db, IDziSlides slides, CancellationToken ct) =>
        await RoomCases.FindAsync(store, db, query.RoomId, query.Caller, query.FileId, VisibleImages.Slides, ct) is { } found
            ? await DziServing.DescriptorAsync(found, $"/api/rooms/{query.RoomId}/media/files/{query.FileId}/dzi_files/", slides, ct)
            : RoomErrors.NotFound;
}

public static class GetRoomDziTileHandler
{
    public static async Task<Result<DziResponse, Error>> Handle(GetRoomDziTile query, RoomStore store, IAppDbContext db, IDziSlides slides, CancellationToken ct) =>
        await RoomCases.FindAsync(store, db, query.RoomId, query.Caller, query.FileId, VisibleImages.Slides, ct) is { } found
            ? await DziServing.TileAsync(found, query.Level, query.Tile, slides, ct)
            : RoomErrors.NotFound;
}

public static class CheckRoomsHandler
{
    public static async Task<Result<Unit, Error>> Handle(CheckRooms query, RoomStore store, IAppDbContext db, UserManager<User> users, CancellationToken ct)
    {
        var rooms = query.Rooms;
        var ids = rooms.SelectMany(r => r.Members.Select(m => m.UserId)).Concat(rooms.Select(r => r.OwnerUserId)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return Unit.Value;
        }

        var valid = await users.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Where(User.CanActWhere)
            .Select(u => new { u.Id, u.SecurityStamp })
            .ToDictionaryAsync(u => u.Id, u => u.SecurityStamp, ct);
        foreach (var room in rooms)
        {
            foreach (var member in room.Members.Where(m => !valid.TryGetValue(m.UserId, out var stamp) || (m.Stamp is not null && m.Stamp != stamp)))
            {
                store.RemoveMember(room.RoomId, member.MemberId);
            }

            if (room.CaseId is { } caseId && !await OwnerMayPresentAsync(room.OwnerUserId, caseId, valid.ContainsKey(room.OwnerUserId), db, users, ct))
            {
                store.EndPresentation(room.RoomId, caseId);
            }
        }

        return Unit.Value;
    }

    private static async Task<bool> OwnerMayPresentAsync(Guid ownerId, Guid caseId, bool canAct, IAppDbContext db, UserManager<User> users, CancellationToken ct)
    {
        if (!canAct || await users.FindByIdAsync(ownerId.ToString()) is not { } owner)
        {
            return false;
        }

        var roles = await users.GetRolesAsync(owner);
        var actor = new Actor(owner.Id, roles.Contains(Roles.Admin), roles.Contains(Roles.Developer), null);
        return await RoomAccess.PresentableBy(db, actor).AnyAsync(c => c.Id == caseId, ct);
    }
}
