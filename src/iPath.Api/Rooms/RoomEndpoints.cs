using System.Security.Claims;
using iPath.Api.Cases;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Files;
using iPath.Application.Rooms;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Wolverine;

namespace iPath.Api.Rooms;

public sealed record StartRoomRequest(Guid? CaseId);

public sealed record JoinRoomRequest(string? Token);

public sealed record SwitchRoomRequest(Guid? CaseId);

public sealed record RoomJoinedDto(Guid RoomId, Guid MemberId, bool IsOwner);

// AUDIO1: a signalling message to one member of the room. Data is opaque text (an SDP or a candidate as JSON); the sender is the caller, never a field here.
public sealed record RoomSignalRequest(Guid To, string? Kind, string? Data);

// The case room (CR1). Rule table, grant table and the answers: the CR1 report (project archive) and api-for-ui.md section 7g. The owner's
// routes (start, mine, invite, candidates, switch) are ordinary signed-in routes. The member routes allow anonymous callers because a
// guest has no account; they resolve the caller themselves (RoomCallers) and answer the one NotFound to anyone who is not a
// member of a live room. A guest reaches nothing but these routes. What needs the database is a handler; the in-memory room
// state machine (join, sync, presenter, leave, invite) is RoomStore, called directly as N1b's broadcaster is.
public static class RoomEndpoints
{
    public static IEndpointRouteBuilder MapRoomEndpoints(this IEndpointRouteBuilder routes)
    {
        // Every room route is limited per user or address (rule S11); routes with a policy of their own (create, join, stream, sync, media) keep theirs.
        var rooms = routes.MapGroup("/rooms").WithTags("Rooms").RequireRateLimiting(RateLimits.RoomMember);

        rooms.MapPost("/", async (StartRoomRequest request, HttpContext http, IOptions<IdentityOptions> identity, IMessageBus bus, ILogger<RoomStore> logger, CancellationToken ct) =>
            {
                var created = await bus.InvokeAsync<Result<RoomJoined, Error>>(new StartRoom(request.CaseId, Stamp(http, identity)), ct);
                if (created.IsSuccess)
                {
                    logger.LogInformation("Room {RoomId} created", created.Value.RoomId);
                }

                return created.ToHttpResult(j => TypedResults.Created($"/api/rooms/{j.RoomId}", new RoomJoinedDto(j.RoomId, j.MemberId, j.IsOwner)));
            })
            .RequireRateLimiting(RateLimits.RoomCreate)
            .Produces<RoomJoinedDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        rooms.MapGet("/mine", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<MyRoomDto>, Error>>(new GetMyRooms(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<MyRoomDto>>();

        rooms.MapPost("/{id:guid}/join", async (Guid id, JoinRoomRequest request, HttpContext http, RoomCallers callers, IMessageBus bus, ILogger<RoomStore> logger, CancellationToken ct) =>
            {
                var caller = await callers.ResolveAsync(http, id, ct);
                if (caller.IsFailure)
                {
                    return ResultHttpMapping.ToProblem(caller.Error);
                }

                var joined = await bus.InvokeAsync<Result<RoomJoined, Error>>(new JoinRoom(id, request.Token, caller.Value), ct);
                if (joined.IsFailure)
                {
                    return ResultHttpMapping.ToProblem(joined.Error);
                }

                if (joined.Value.GuestSecret is { } secret)
                {
                    http.Response.Cookies.Append(RoomCallers.CookieName(id), secret, new CookieOptions
                    {
                        HttpOnly = true,
                        Secure = true,
                        SameSite = SameSiteMode.Strict,
                        Path = RoomCallers.CookiePath(id),
                        IsEssential = true,
                    });
                    logger.LogInformation("A guest joined room {RoomId}", id);
                }

                return TypedResults.Ok(new RoomJoinedDto(joined.Value.RoomId, joined.Value.MemberId, joined.Value.IsOwner));
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.RoomJoin)
            .Produces<RoomJoinedDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        rooms.MapGet("/{id:guid}", async (Guid id, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.Snapshot(id, caller) is { } snapshot ? Result<RoomSnapshot, Error>.Success(snapshot) : RoomErrors.NotFound, TypedResults.Ok, ct))
            .AllowAnonymous()
            .Produces<RoomSnapshot>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        rooms.MapGet("/{id:guid}/stream", RoomStream.RunAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.RoomStream)
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        rooms.MapPost("/{id:guid}/leave", async (Guid id, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
            {
                var result = await WithCallerAsync(http, id, callers, caller => store.Leave(id, caller), _ => TypedResults.NoContent(), ct);
                http.Response.Cookies.Delete(RoomCallers.CookieName(id), new CookieOptions { Path = RoomCallers.CookiePath(id), Secure = true, SameSite = SameSiteMode.Strict, HttpOnly = true });
                return result;
            })
            .AllowAnonymous()
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        MapAudio(rooms);

        // ROOMCHAT1: the room's chat. Any member with an open stream, a guest included; the message reaches every open stream of the room as an
        // "event: chat". Memory only, so allowed while read-only. The text is never logged.
        rooms.MapPost("/{id:guid}/chat", async (Guid id, RoomChatRequest request, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.SendChat(id, caller, request.Text), _ => TypedResults.NoContent(), ct))
            .AllowAnonymous()
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        rooms.MapPost("/{id:guid}/sync", async (Guid id, RoomSync request, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.Sync(id, caller, request), _ => TypedResults.NoContent(), ct))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.RoomSync)
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        rooms.MapPost("/{id:guid}/presenter", async (Guid id, RoomPresenterRequest request, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.SetPresenter(id, caller, request), _ => TypedResults.NoContent(), ct))
            .AllowAnonymous()
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        rooms.MapPost("/{id:guid}/case", async (Guid id, SwitchRoomRequest request, HttpContext http, IOptions<IdentityOptions> identity, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new SwitchRoomCase(id, request.CaseId, Stamp(http, identity)), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        rooms.MapPost("/{id:guid}/close", async (Guid id, HttpContext http, IOptions<IdentityOptions> identity, IMessageBus bus, ILogger<RoomStore> logger, CancellationToken ct) =>
            {
                var closed = await bus.InvokeAsync<Result<Unit, Error>>(new CloseRoom(id, Stamp(http, identity)), ct);
                if (closed.IsSuccess)
                {
                    logger.LogInformation("Room {RoomId} closed by its owner", id);
                }

                return closed.ToHttpResult(_ => TypedResults.NoContent());
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        rooms.MapGet("/{id:guid}/cases", async (Guid id, HttpContext http, IOptions<IdentityOptions> identity, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<RoomCandidateDto>, Error>>(new GetRoomCandidates(id, Stamp(http, identity)), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<RoomCandidateDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        rooms.MapPost("/{id:guid}/invite", async (Guid id, HttpContext http, IOptions<IdentityOptions> identity, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<RoomInviteDto, Error>>(new CreateRoomInvite(id, Stamp(http, identity)), ct))
                    .ToHttpResult(invite => TypedResults.Created($"/api/rooms/{id}", invite)))
            .Produces<RoomInviteDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        rooms.MapGet("/{id:guid}/case-view", async (Guid id, HttpContext http, RoomCallers callers, IMessageBus bus, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => bus.InvokeAsync<Result<RoomCaseView, Error>>(new GetRoomCaseView(id, caller), ct), TypedResults.Ok, ct))
            .AllowAnonymous()
            .Produces<RoomCaseView>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        MapMedia(rooms);
        return routes;
    }

    // AUDIO1: live audio between the members' browsers (WebRTC, audio only). The server only keeps who is in the audio, hands out short-lived TURN
    // credentials and passes signalling messages (offer, answer, candidate) from one audio member to another; it never sees the audio and
    // keeps no message. All are member routes (a guest included; switch only for the owner), allowed while the server is read-only, like leave.
    private static void MapAudio(RouteGroupBuilder rooms)
    {
        var audio = rooms.MapGroup("/{id:guid}/audio").AllowAnonymous().AllowedWhileReadOnly();

        // AUDIO2: the owner switches the voice room on or off (a member who is not the owner: 403 Room.NotOwner; anyone else: the one 404).
        audio.MapPost("/switch", async (Guid id, RoomAudioSwitchRequest request, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.SetAudio(id, caller, request.On), _ => TypedResults.NoContent(), ct))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        audio.MapPost("/credentials", async (Guid id, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return await WithCallerAsync(http, id, callers, caller => store.AudioCredentials(id, caller), TypedResults.Ok, ct);
            })
            .Produces<RoomAudioCredentials>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        audio.MapPost("/join", async (Guid id, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.AudioJoin(id, caller), TypedResults.Ok, ct))
            .Produces<RoomAudioJoined>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        audio.MapPost("/leave", async (Guid id, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.AudioLeave(id, caller), _ => TypedResults.NoContent(), ct))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        audio.MapPost("/signal", async (Guid id, RoomSignalRequest request, HttpContext http, RoomCallers callers, RoomStore store, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => store.SendSignal(id, caller, request.To, request.Kind, request.Data), _ => TypedResults.NoContent(), ct))
            .RequireRateLimiting(RateLimits.RoomSignal)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    // The grant table's routes: the files of the presented case, for a member of the room (the only routes that honour the grant).
    private static void MapMedia(RouteGroupBuilder rooms)
    {
        var media = rooms.MapGroup("/{id:guid}/media").RequireRateLimiting(RateLimits.Files).AllowAnonymous();

        media.MapGet("/images/{imageId:guid}", async (Guid id, Guid imageId, HttpContext http, RoomCallers callers, IMessageBus bus, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => bus.InvokeAsync<Result<ImageFile, Error>>(new GetRoomImage(id, caller, imageId), ct), file => CaseEndpoints.Send(http, file, $"\"{imageId:N}\""), ct))
            .Produces<Stream>(StatusCodes.Status200OK, "image/jpeg", "image/png", "image/gif", "image/bmp", "image/tiff", "image/webp")
            .ProducesProblem(StatusCodes.Status404NotFound);

        media.MapGet("/images/{imageId:guid}/thumbnails/{size}", async (Guid id, Guid imageId, string size, HttpContext http, RoomCallers callers, IMessageBus bus, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => bus.InvokeAsync<Result<ImageFile, Error>>(new GetRoomThumbnail(id, caller, imageId, size), ct), file => CaseEndpoints.Send(http, file, $"\"{imageId:N}-{size}\""), ct))
            .Produces<Stream>(StatusCodes.Status200OK, IThumbnails.ContentType)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        media.MapGet("/files/{fileId:guid}/dzi", async (Guid id, Guid fileId, HttpContext http, RoomCallers callers, IMessageBus bus, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => bus.InvokeAsync<Result<DziResponse, Error>>(new GetRoomDzi(id, caller, fileId), ct), slide => CaseEndpoints.SendSlide(http, slide, CaseEndpoints.ImageCacheControl), ct))
            .Produces<byte[]>(StatusCodes.Status200OK, DziHandlers.DescriptorContentType)
            .ProducesProblem(StatusCodes.Status404NotFound);

        media.MapGet("/files/{fileId:guid}/dzi_files/{level}/{tile}", async (Guid id, Guid fileId, string level, string tile, HttpContext http, RoomCallers callers, IMessageBus bus, CancellationToken ct) =>
                await WithCallerAsync(http, id, callers, caller => bus.InvokeAsync<Result<DziResponse, Error>>(new GetRoomDziTile(id, caller, fileId, level, tile), ct), slide => CaseEndpoints.SendSlide(http, slide, CaseEndpoints.ImageCacheControl), ct))
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg", "image/webp")
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static string? Stamp(HttpContext http, IOptions<IdentityOptions> identity) =>
        http.User.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType);

    private static async Task<IResult> WithCallerAsync<TValue>(HttpContext http, Guid roomId, RoomCallers callers, Func<RoomCaller, Result<TValue, Error>> action, Func<TValue, IResult> onSuccess, CancellationToken ct)
    {
        var caller = await callers.ResolveAsync(http, roomId, ct);
        return caller.IsFailure ? ResultHttpMapping.ToProblem(caller.Error) : action(caller.Value).ToHttpResult(onSuccess);
    }

    private static async Task<IResult> WithCallerAsync<TValue>(HttpContext http, Guid roomId, RoomCallers callers, Func<RoomCaller, Task<Result<TValue, Error>>> action, Func<TValue, IResult> onSuccess, CancellationToken ct)
    {
        var caller = await callers.ResolveAsync(http, roomId, ct);
        return caller.IsFailure ? ResultHttpMapping.ToProblem(caller.Error) : (await action(caller.Value)).ToHttpResult(onSuccess);
    }
}
