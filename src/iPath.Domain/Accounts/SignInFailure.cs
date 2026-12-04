namespace iPath.Domain.Accounts;

// D1: one failed sign-in from one network address (a wrong password, an unknown identifier, a locked account): the
// per-address limit counts these rows. BlockedUntil is set on the failure that reached the block limit. Only failures
// are stored, and the daily sweep deletes the rows that no longer count. Append-only, like the audit log: no audit
// fields. Address: as ASP.NET sees the remote end (behind a trusted proxy, the forwarded client address).
public sealed class SignInFailure
{
    public const int AddressMaxLength = 64;

    public SignInFailure(Guid id, string address, DateTimeOffset occurredOn, DateTimeOffset? blockedUntil)
    {
        Id = id;
        Address = address;
        OccurredOn = occurredOn;
        BlockedUntil = blockedUntil;
    }

    public Guid Id { get; private set; }

    public string Address { get; private set; }

    public DateTimeOffset OccurredOn { get; private set; }

    public DateTimeOffset? BlockedUntil { get; private set; }
}
