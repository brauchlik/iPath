using System.Reflection;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Application.Push;
using iPath.Domain.Common;
using iPath.Domain.Devices;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Devices;

// PushOn: only in the device's own read (GET /api/devices/self): whether this server uses push (PUSH1), so the app asks Firebase for a token only then. Never the token.
public sealed record DeviceDto(Guid Id, string Name, DateTimeOffset PairedOn, DateTimeOffset? LastUsedOn, bool Expired, bool? PushOn = null);

// Server: App:PublicBaseUrl without the closing slash. PairingUri: what the QR code holds.
public sealed record PairingCodeDto(string Code, DateTimeOffset ExpiresOn, int ExpiresInSeconds, string Server, string PairingUri);

// Token: shown once, here only; the table holds its hash.
public sealed record PairedDeviceDto(Guid DeviceId, string Token, string? DisplayName);

// VERSION2: Commit (short hash, "unknown" without build arguments) and BuiltOn (UTC, null when not given) say which build runs; the two older fields are unchanged.
public sealed record ApiVersionDto(string ApiVersion, string MinimumAppVersion, string Commit, DateTimeOffset? BuiltOn);

// To the account's address when a device is paired: what, when and where to remove it. Never the token or the code.
public sealed record DevicePairedMail(string UserName, string DeviceName, DateTimeOffset PairedOn, string Link) : IMailModel
{
    public static string TemplateName => "DevicePaired";
}

internal static class OwnDevices
{
    public static async Task<List<Device>> ActiveAsync(IAppDbContext db, Guid accountId, MobileSettings settings, DateTimeOffset now, CancellationToken ct) =>
        (await db.Devices.Where(d => d.AccountId == accountId && d.RemovedOn == null).ToListAsync(ct))
            .Where(d => d.IsActive(now, settings.TokenUnusedFor))
            .ToList();
}

// Signed-in web session only (the endpoint carries no device marker): a code for the caller's own account.
public sealed record CreatePairingCode;

public static class CreatePairingCodeHandler
{
    public static async Task<Result<PairingCodeDto, Error>> Handle(
        CreatePairingCode command,
        IAuthorizer authorizer,
        IAppDbContext db,
        PairingCodes codes,
        MobileSettings settings,
        AccountSettings account,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if ((await OwnDevices.ActiveAsync(db, actor.Value.UserId, settings, clock.UtcNow, ct)).Count >= settings.MaxDevicesPerAccount)
        {
            return DeviceErrors.LimitReached(settings.MaxDevicesPerAccount);
        }

        var issued = codes.Create(actor.Value.UserId);
        var server = account.PublicBaseUrl.ToString().TrimEnd('/');
        return new PairingCodeDto(
            issued.Code,
            issued.ExpiresOn,
            (int)Math.Ceiling((issued.ExpiresOn - clock.UtcNow).TotalSeconds),
            server,
            $"ipath://pair?server={Uri.EscapeDataString(server)}&code={issued.Code}");
    }
}

// Anonymous: the app has no session yet, the code is the proof. The endpoint runs it in the creator's turn.
// The code is used up first: a code that fails a later check (the account cannot act, the limit) is gone too.
public sealed record RedeemPairingCode(string? Code, string? DeviceName);

public static class RedeemPairingCodeHandler
{
    public static async Task<Result<PairedDeviceDto, Error>> Handle(
        RedeemPairingCode command,
        PairingCodes codes,
        UserManager<User> users,
        IAppDbContext db,
        MobileSettings settings,
        AccountSettings account,
        IMailQueue mail,
        IOperationClock clock,
        CancellationToken ct)
    {
        if (codes.Take(command.Code) is not { } accountId)
        {
            return DeviceErrors.CodeInvalid;
        }

        var user = await users.FindByIdAsync(accountId.ToString());
        if (user is null || user.ActRefusal() is not null)
        {
            return DeviceErrors.CodeInvalid;
        }

        var name = Device.CleanName(command.DeviceName);
        if (name.IsFailure)
        {
            return name.Error;
        }

        if ((await OwnDevices.ActiveAsync(db, accountId, settings, clock.UtcNow, ct)).Count >= settings.MaxDevicesPerAccount)
        {
            return DeviceErrors.LimitReached(settings.MaxDevicesPerAccount);
        }

        var (token, hash) = DeviceTokens.Generate();
        var device = Device.Pair(Guid.CreateVersion7(), accountId, name.Value, hash, clock.UtcNow);
        db.Devices.Add(device);
        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == accountId, ct);
        mail.EnqueueValidated(user.Email, new DevicePairedMail(user.UserName!, device.Name, device.PairedOn, account.DevicesLink));
        return new PairedDeviceDto(device.Id, token, PersonNames.FullName(profile?.FirstName, profile?.FamilyName) ?? PersonNames.ShownUserName(user.UserName));
    }
}

public sealed record ListMyDevices : IQuery<Result<IReadOnlyList<DeviceDto>, Error>>;

public static class ListMyDevicesHandler
{
    public static async Task<Result<IReadOnlyList<DeviceDto>, Error>> Handle(
        ListMyDevices query,
        IAuthorizer authorizer,
        IAppDbContext db,
        MobileSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var devices = await db.Devices.AsNoTracking().Where(d => d.AccountId == actor.Value.UserId && d.RemovedOn == null).ToListAsync(ct);
        return devices
            .OrderByDescending(d => d.PairedOn)
            .Select(d => To(d, settings, clock.UtcNow))
            .ToList();
    }

    internal static DeviceDto To(Device device, MobileSettings settings, DateTimeOffset now) =>
        new(device.Id, device.Name, device.PairedOn, device.LastUsedOn, device.IsExpired(now, settings.TokenUnusedFor));
}

// The one thing a paired device may read about devices: itself.
public sealed record GetMyDeviceInfo : IQuery<Result<DeviceDto, Error>>;

public static class GetMyDeviceInfoHandler
{
    public static async Task<Result<DeviceDto, Error>> Handle(
        GetMyDeviceInfo query,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IAppDbContext db,
        MobileSettings settings,
        IPushStatus push,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (currentUser.DeviceId is not { } id
            || await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id && d.AccountId == actor.Value.UserId && d.RemovedOn == null, ct) is not { } device)
        {
            return DeviceErrors.NotFound;
        }

        return ListMyDevicesHandler.To(device, settings, clock.UtcNow) with { PushOn = (await push.GetAsync(ct)).IsOn };
    }
}

public sealed record RemoveMyDevice(Guid DeviceId);

public static class RemoveMyDeviceHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RemoveMyDevice command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == command.DeviceId && d.AccountId == actor.Value.UserId && d.RemovedOn == null, ct);
        if (device is null)
        {
            return DeviceErrors.NotFound;
        }

        device.Remove(clock.UtcNow);
        return Unit.Value;
    }
}

// A paired device removes itself and only itself: the id comes from the token's own device claim, never from the request.
public sealed record RemoveOwnDevice;

public static class RemoveOwnDeviceHandler
{
    public static async Task<Result<Guid, Error>> Handle(
        RemoveOwnDevice command,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IAppDbContext db,
        IOperationClock clock,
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

        device.Remove(clock.UtcNow);
        return device.Id;
    }
}

// Anonymous and cheap: the app asks before it signs in. Nothing else about the server.
public sealed record GetApiVersion : IQuery<ApiVersionDto>;

public static class GetApiVersionHandler
{
    public static ApiVersionDto Handle(GetApiVersion query, MobileSettings settings, BuildInfo build)
    {
        return new ApiVersionDto(ServerVersion.Current, settings.MinimumAppVersion, build.Commit, build.BuiltOn);
    }
}

public static class DeviceRemoval
{
    // The recovery steps (a password reset by link, an admin's password, the break-glass reset) throw everyone else out, so they end the
    // account's devices too; the own, signed-in password change does not. The open streams close after the save (AppDbContext).
    public static async Task RemoveAllAsync(IAppDbContext db, Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var device in await db.Devices.Where(d => d.AccountId == accountId && d.RemovedOn == null).ToListAsync(ct))
        {
            device.Remove(now);
        }
    }
}
