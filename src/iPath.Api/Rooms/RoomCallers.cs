using System.Security.Claims;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Application.Rooms;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace iPath.Api.Rooms;

// Who is asking a room route (CR1 rule table J, R). The member routes allow anonymous callers on purpose, because a guest has no
// account; so they do themselves what the fallback policy and the terms gate do for every other route: a signed-in caller must be
// able to act and must have accepted the terms, and a caller with neither a session nor the room's cookie is nobody (the store
// answers the uniform NotFound). The guest cookie is scoped to one room (its path), HttpOnly, Secure and Strict.
public sealed class RoomCallers(IAuthorizer authorizer, UserManager<User> users, IAppDbContext db, IOptions<IdentityOptions> identity)
{
    public static string CookieName(Guid roomId) => $"iPath.Room.{roomId:N}";

    public static string CookiePath(Guid roomId) => $"/api/rooms/{roomId}";

    public async Task<Result<RoomCaller, Error>> ResolveAsync(HttpContext http, Guid roomId, CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated == true)
        {
            return await SignedInAsync(http, ct);
        }

        return RoomCaller.Guest(http.Request.Cookies[CookieName(roomId)]);
    }

    private async Task<Result<RoomCaller, Error>> SignedInAsync(HttpContext http, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var user = await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == actor.Value.UserId, ct);
        if (user is null)
        {
            return AccountErrors.NotSignedIn;
        }

        return await TermsGate.RefusalAsync(user, db, ct) is { } refusal
            ? refusal
            : RoomCaller.User(actor.Value.UserId, http.User.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType));
    }
}
