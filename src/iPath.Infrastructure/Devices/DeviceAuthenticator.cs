using iPath.Application.Devices;
using iPath.Domain.Common;
using iPath.Domain.Devices;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace iPath.Infrastructure.Devices;

public sealed record AuthenticatedDevice(Guid DeviceId, Guid AccountId);

public sealed record DeviceAuthentication(AuthenticatedDevice? Device, Error? Refusal);

// The sign-in of a bearer request, every request: the token's hash names a device that is not removed and not unused for too long, and
// the account passes the cookie's own check (User.ActRefusal: banned, disabled, not confirmed, locked by an admin, not taken over; a
// deleted account has no row). Roles and the terms gate are not decided here; they are, as for a cookie, by the authorizer and the gate.
// Scoped, with the request's context: it reads without tracking and writes LastUsedOn with one set-based update, so nothing a later
// SaveChanges of the request saves can carry it, no audit field is stamped, and the write happens at most once per granularity.
public sealed class DeviceAuthenticator(AppDbContext db, MobileSettings settings, TimeProvider time)
{
    public async Task<DeviceAuthentication> AuthenticateAsync(string token, CancellationToken ct)
    {
        var hash = DeviceTokens.Hash(token);
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.TokenHash == hash, ct);
        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        if (device is null)
        {
            return new(null, DeviceErrors.Refused);
        }

        if (device.RemovedOn is not null)
        {
            return new(null, DeviceErrors.Removed);
        }

        if (device.IsExpired(now, settings.TokenUnusedFor))
        {
            return new(null, DeviceErrors.Expired);
        }

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == device.AccountId, ct);
        if (user is null || user.ActRefusal() is not null)
        {
            return new(null, DeviceErrors.Refused);
        }

        if (device.LastUsedOn is null || now - device.LastUsedOn >= MobileSettings.LastUsedGranularity)
        {
            var threshold = now - MobileSettings.LastUsedGranularity;
            await db.Devices
                .Where(d => d.Id == device.Id && (d.LastUsedOn == null || d.LastUsedOn <= threshold))
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastUsedOn, now), ct);
        }

        return new(new AuthenticatedDevice(device.Id, device.AccountId), null);
    }
}
