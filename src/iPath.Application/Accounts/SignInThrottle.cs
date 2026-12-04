using System.Net;
using System.Net.Sockets;
using iPath.Application.Abstractions;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Accounts;

// "SignIn:AddressLimit" (D1): failed sign-ins from one network address within Window are counted. From SlowAfter on,
// every sign-in from that address waits Delay per failure over the limit (at most MaxDelay); the failure that reaches
// BlockAfter blocks the address for BlockDuration. The account lockout (5 failures, 15 minutes) stays as second line.
public sealed record SignInThrottleSettings(int SlowAfter, int BlockAfter, TimeSpan Window, TimeSpan BlockDuration, TimeSpan Delay, TimeSpan MaxDelay)
{
    public const string SectionName = "SignIn:AddressLimit";

    public static readonly SignInThrottleSettings Defaults = new(
        SlowAfter: 10,
        BlockAfter: 50,
        Window: TimeSpan.FromMinutes(15),
        BlockDuration: TimeSpan.FromMinutes(15),
        Delay: TimeSpan.FromSeconds(1),
        MaxDelay: TimeSpan.FromSeconds(5));

    public TimeSpan DelayFor(int failures) =>
        failures < SlowAfter ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Min(MaxDelay.Ticks, Delay.Ticks * (failures - SlowAfter + 1)));
}

// Before any lookup or hash: a blocked address gets 429 SignIn.AddressBlocked whatever it names (an existing account, an
// unknown one, the right password), so the block tells nothing about accounts. A slowed address waits here, on the
// injected clock, before the sign-in goes on.
public sealed record ThrottleSignIn(string Address) : IQuery<Result<Unit, Error>>;

public static class ThrottleSignInHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        ThrottleSignIn query,
        IAppDbContext db,
        SignInThrottleSettings settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var address = SignInAddress.Normalize(query.Address);
        if (await db.SignInFailures.AnyAsync(f => f.Address == address && f.BlockedUntil > now, ct))
        {
            return AccountErrors.AddressBlocked;
        }

        var since = now - settings.Window;
        var failures = await db.SignInFailures.CountAsync(f => f.Address == address && f.OccurredOn > since, ct);
        var delay = settings.DelayFor(failures);
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, time, ct);
        }

        return Unit.Value;
    }
}

// Counted for a wrong password, an unknown identifier and a locked account alike (the same 401), never for the right
// password.
public sealed record RecordSignInFailure(string Address);

public static class RecordSignInFailureHandler
{
    public static async Task Handle(
        RecordSignInFailure command,
        IAppDbContext db,
        SignInThrottleSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var now = clock.UtcNow;
        var address = SignInAddress.Normalize(command.Address);
        var since = now - settings.Window;
        var failures = await db.SignInFailures.CountAsync(f => f.Address == address && f.OccurredOn > since, ct) + 1;
        DateTimeOffset? blockedUntil = failures >= settings.BlockAfter ? now + settings.BlockDuration : null;
        db.SignInFailures.Add(new SignInFailure(Guid.CreateVersion7(now), address, now, blockedUntil));
    }
}

// The key a network address is counted under (D1 fix round): an IPv4-mapped IPv6 address as its IPv4 address, any other
// IPv6 address by its /64 prefix (one subscriber usually holds a whole /64, so counting single addresses would let it
// rotate). No address (a connection without a remote end, e.g. a test host) gives no key: nothing is counted then,
// instead of every such request sharing one bucket.
public static class SignInAddress
{
    public static string? Key(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    public static string Normalize(string address) =>
        address.Length > SignInFailure.AddressMaxLength ? address[..SignInFailure.AddressMaxLength] : address;
}
