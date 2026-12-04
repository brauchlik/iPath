using iPath.Application.Push;

namespace iPath.Api.Tests.Infrastructure;

// PUSH1: the push sender of every test host. A real push is never sent from a test: the real sender (the only code that calls Google) is replaced here, and the
// named "fcm" HttpClient of the host is replaced by a handler that refuses every request (RefusingHandler), so even a path around the interface reaches nothing.
public sealed class FakePushSender : IPushSender
{
    private readonly List<(string Token, PushMessage Message)> _sent = [];
    private readonly Lock _lock = new();

    // What the sender answers; a test replaces it. Throw to prove that a failing sender never reaches the bell row.
    public Func<string, PushMessage, PushSendOutcome> Respond { get; set; } = (_, _) => PushSendOutcome.Sent;

    // How long a call takes (a stalled FCM). The caller's token ends it.
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public IReadOnlyList<(string Token, PushMessage Message)> Sent
    {
        get
        {
            lock (_lock)
            {
                return [.. _sent];
            }
        }
    }

    public int Calls { get; private set; }

    public void Reset()
    {
        lock (_lock)
        {
            _sent.Clear();
            Calls = 0;
        }

        Respond = (_, _) => PushSendOutcome.Sent;
        Delay = TimeSpan.Zero;
    }

    public async Task<PushSendOutcome> SendAsync(EffectivePush push, string token, PushMessage message, CancellationToken ct)
    {
        lock (_lock)
        {
            Calls++;
            _sent.Add((token, message));
        }

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, ct);
        }

        return Respond(token, message);
    }
}

// Any request through the "fcm" client in a test host is a bug of the test: it fails at once.
public sealed class RefusingHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A test host must never call the FCM or Google address.");
}
