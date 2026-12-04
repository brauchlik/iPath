namespace iPath.Domain.Accounts;

// Disabled: an imported account nobody came back for (A4); only a reset (reactivation) link brings it back.
// Banned: set by an admin (A5); the owner cannot recover it, and reset or reactivation requests are ignored.
public enum AccountStatus
{
    Active,
    Disabled,
    Banned,
}
