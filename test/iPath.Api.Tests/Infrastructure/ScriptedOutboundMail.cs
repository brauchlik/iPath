using System.Collections.Concurrent;
using iPath.Application.Mail;
using iPath.Infrastructure.Mail;
using iPath.Infrastructure.Persistence;

namespace iPath.Api.Tests.Infrastructure;

// Wraps the real SMTP sender. For a recipient a test has scripted, the send first blocks or fails; every other
// recipient goes straight to Mailpit. Scoped, so a script can change the attempt's own AppDbContext.
public sealed class ScriptedOutboundMail(SmtpOutboundMail smtp, SendScripts scripts, AppDbContext db) : IOutboundMail
{
    public async Task SendAsync(OutgoingMail mail, CancellationToken ct)
    {
        if (scripts.TryTake(mail.Recipient, out var script))
        {
            await script(db, ct);
        }

        await smtp.SendAsync(mail, ct);
    }
}

public sealed class SendScripts
{
    private readonly ConcurrentDictionary<string, Func<AppDbContext, CancellationToken, Task>> _scripts = new();

    // The first send to the recipient waits until the test releases it (or the attempt is cancelled); later sends
    // go through.
    public SendGate Block(string recipient)
    {
        var gate = new SendGate();
        _scripts[recipient] = (_, ct) => gate.WaitAsync(ct);
        return gate;
    }

    // The first send to the recipient runs the script, which may change the attempt's AppDbContext and throw.
    public void Arm(string recipient, Action<AppDbContext> script) =>
        _scripts[recipient] = (db, _) =>
        {
            script(db);
            return Task.CompletedTask;
        };

    internal bool TryTake(string recipient, out Func<AppDbContext, CancellationToken, Task> script) =>
        _scripts.TryRemove(recipient, out script!);
}

public sealed class SendGate
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Entered => _entered.Task;

    // True when the blocked send was cancelled, false when it was released.
    public Task<bool> Ended => _ended.Task;

    public void Release() => _released.TrySetResult();

    internal async Task WaitAsync(CancellationToken ct)
    {
        _entered.TrySetResult();
        try
        {
            await _released.Task.WaitAsync(ct);
            _ended.TrySetResult(false);
        }
        catch (OperationCanceledException)
        {
            _ended.TrySetResult(true);
            throw;
        }
    }
}
