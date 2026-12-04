namespace iPath.Application.Accounts;

// The one rule for marking an imported account "keep on re-import" (KeepOnReimport) after a change by someone other than its
// owner (H1 rule table K, the H1 report (project archive)). Every writer that changes an account's profile or memberships calls one of
// these; the account commands of A4 (ban, lock, role, names) mark inside User itself.
// Why the two rules differ (the architect, 8 Nov): "An explicit admin PROFILE edit pins the account even while it awaits takeover: the admin
// deliberately changed the person's data, and the import owner decided it. A MEMBERSHIP change says nothing about the person's profile, so it
// pins only accounts that can act; otherwise a group change would freeze stale legacy data."
public static class AdminChanges
{
    // K1 (the import owner, X1a): an admin's profile edit always marks, also an account that awaits its takeover, but only when the
    // profile actually changed; an unchanged save does not protect the account.
    public static void Profile(User user, bool changed)
    {
        if (changed)
        {
            user.ChangedByAdmin();
        }
    }

    // K3 (M1 B1): a membership row change marks only an account that can act, so banning or removing an account that still awaits its
    // takeover does not pin its legacy profile against the re-import.
    public static void Membership(User user)
    {
        if (user.ActRefusal() is null)
        {
            user.ChangedByAdmin();
        }
    }
}
