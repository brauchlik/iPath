using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace SlideConverter.App;

/// <summary>
/// One program per user: the first start keeps a named mutex and listens on a named pipe; a later start (also the one the browser makes with an
/// <c>ipath-wsi://</c> link) hands its command-line text to the first and exits. The pipe is for the current user only. What arrives is only
/// text (at most <see cref="MaxBytes"/> bytes, one message); the receiver decides what to do with it.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const int MaxBytes = 4096;
    private readonly Mutex? _mutex;
    private readonly string _pipe;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public bool IsFirst { get; }

    public SingleInstance(string? name = null)
    {
        var id = name ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + Environment.MachineName)))[..16];
        _pipe = "iPathSlideConverter-" + id;
        _mutex = new Mutex(initiallyOwned: true, "Local\\" + _pipe, out var created);
        IsFirst = created;
        if (!created)
        {
            _mutex.Dispose();
            _mutex = null;
        }
    }

    /// <summary>
    /// Hands this start's text to the running program: a two-byte length, the text, and the running program answers with one byte once it has
    /// the text; only then is the text delivered (a text that was not acknowledged is sent again, up to three times). False when it could not be
    /// reached (the first start may still be starting).
    /// </summary>
    public bool Send(string text, int timeoutMs = 4000)
    {
        var bytes = Encoding.UTF8.GetBytes(text.Length > MaxBytes ? text[..MaxBytes] : text);
        var message = new byte[2 + Math.Min(bytes.Length, MaxBytes)];
        message[0] = (byte)(message.Length - 2 >> 8);
        message[1] = (byte)(message.Length - 2 & 0xFF);
        Array.Copy(bytes, 0, message, 2, message.Length - 2);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                client.Connect(timeoutMs);
                client.Write(message, 0, message.Length);
                client.Flush();
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var ack = new byte[1];
                if (client.ReadAsync(ack, 0, 1, wait.Token).GetAwaiter().GetResult() == 1)
                {
                    return true;
                }
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Try again: the running program may be between two listeners.
            }
        }
        return false;
    }

    private readonly object _lock = new();
    private readonly Queue<string> _early = new();
    private Action<string>? _handler;

    /// <summary>
    /// Starts listening at once (call it right after <see cref="IsFirst"/> is known, before the slow start-up): what a later start sends before
    /// <see cref="Handle"/> is set is kept (at most 16 texts) and handed over then.
    /// </summary>
    public void Listen()
    {
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var header = new byte[2];
                    await server.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
                    var length = header[0] << 8 | header[1];
                    var buffer = new byte[Math.Min(length, MaxBytes)];
                    await server.ReadExactlyAsync(buffer, timeout.Token).ConfigureAwait(false);
                    await server.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
                    await server.FlushAsync(timeout.Token).ConfigureAwait(false);
                    Deliver(Encoding.UTF8.GetString(buffer));
                }
                catch (OperationCanceledException)
                {
                    // Stopping, or a sender that stalled: the next one is waited for.
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException)
                {
                    // The pipe cannot be opened (the name is blocked): wait before trying again, never spin.
                    try
                    {
                        await Task.Delay(500, _stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        });
    }

    private void Deliver(string text)
    {
        Action<string>? handler;
        lock (_lock)
        {
            handler = _handler;
            if (handler is null)
            {
                if (_early.Count < 16)
                {
                    _early.Enqueue(text);
                }
                return;
            }
        }
        handler(text);
    }

    /// <summary>Sets what happens with each text a later start sends; the texts that came earlier are handed over now, in order.</summary>
    public void Handle(Action<string> received)
    {
        List<string> waiting;
        lock (_lock)
        {
            waiting = [.. _early];
            _early.Clear();
            _handler = received;
        }
        foreach (var text in waiting)
        {
            received(text);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop?.Wait(1000);
        }
        catch (AggregateException)
        {
        }
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        _stop.Dispose();
    }
}
