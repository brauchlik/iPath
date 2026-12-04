namespace iPath.Application.Abstractions;

// EMAILIN1: the background mail import makes a case as the person who sent the mail, through the same handlers a request would use (so the rules, the audit
// stamps, the notifications and the quotas are the normal ones). Inside the scope the current user is that account. It is only read where there is no
// HTTP request (ICurrentUser implementations ignore it for a request), and only the importer opens it, after it has matched the sender to an account that can act.
public static class ActingAs
{
    private static readonly AsyncLocal<Guid?> Current = new();

    public static Guid? AccountId => Current.Value;

    public static IDisposable Begin(Guid accountId)
    {
        var before = Current.Value;
        Current.Value = accountId;
        return new Scope(before);
    }

    private sealed class Scope(Guid? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}
