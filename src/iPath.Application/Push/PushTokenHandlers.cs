using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Devices;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Push;

// PUSH1: the phone's registration token. Both calls act on the caller's OWN device only: the id comes from the token's device claim (ICurrentUser.DeviceId), never from
// the request (ADR 0002). The token is never returned, logged or audited.
public sealed record SetOwnPushToken(string? Token)
{
    // The generated print of a record would list the token.
    private bool PrintMembers(System.Text.StringBuilder builder) => false;
}

public static class SetOwnPushTokenHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SetOwnPushToken command,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IPushStatus push,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // Off (or not usable): nothing is stored.
        if (!(await push.GetAsync(ct)).IsOn)
        {
            return DeviceErrors.PushOff;
        }

        var token = Device.CleanPushToken(command.Token);
        if (token.IsFailure)
        {
            return token.Error;
        }

        if (currentUser.DeviceId is not { } id
            || await db.Devices.SingleOrDefaultAsync(d => d.Id == id && d.AccountId == actor.Value.UserId && d.RemovedOn == null, ct) is not { } device)
        {
            return DeviceErrors.NotFound;
        }

        // The same phone paired again keeps its Firebase token: the older row of it must not get a second push.
        foreach (var other in await db.Devices.Where(d => d.PushToken == token.Value && d.Id != device.Id).ToListAsync(ct))
        {
            other.ClearPushToken();
        }

        device.SetPushToken(token.Value);
        return Unit.Value;
    }
}

public sealed record ClearOwnPushToken;

public static class ClearOwnPushTokenHandler
{
    // Allowed whatever the switch says: clearing is what the app does when it is unpaired or signed out.
    public static async Task<Result<Unit, Error>> Handle(
        ClearOwnPushToken command,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (currentUser.DeviceId is not { } id
            || await db.Devices.SingleOrDefaultAsync(d => d.Id == id && d.AccountId == actor.Value.UserId && d.RemovedOn == null, ct) is not { } device)
        {
            return DeviceErrors.NotFound;
        }

        device.ClearPushToken();
        return Unit.Value;
    }
}
