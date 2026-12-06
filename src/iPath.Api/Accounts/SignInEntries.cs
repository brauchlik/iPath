using iPath.Api.Security;
using iPath.Application.Accounts;
using Wolverine;

namespace iPath.Api.Accounts;

// SIGNIN1: the entry of a failed sign-in must never change what the caller gets: the Identity lockout and the per-address count, both committed already,
// are the controls; the entry is evidence only. So a write that fails is dropped and logged with the account id and the exception type only (never the
// identifier, the address or the exception's text). The successful sign-in is the opposite: no entry, no cookie (the endpoints let that one throw).
// The password login writes its failure entry inside its use case (LogInHandler); this is for the paths that do not.
internal static class SignInEntries
{
    public static async Task TryRecordFailureAsync(
        IMessageBus bus,
        AccountGate gate,
        ILoggerFactory loggers,
        Guid accountId,
        string reason,
        string? address,
        CancellationToken ct)
    {
        try
        {
            await gate.RunAsync(AccountEndpoints.AccountKey(accountId), async () =>
            {
                await bus.InvokeAsync(new RecordSignInFailed(accountId, reason, address), ct);
                return true;
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            loggers.CreateLogger("iPath.Api.Accounts.SignInEntries")
                .LogWarning("The sign-in failure entry for account {AccountId} was not written ({ExceptionType})", accountId, e.GetType().Name);
        }
    }
}
