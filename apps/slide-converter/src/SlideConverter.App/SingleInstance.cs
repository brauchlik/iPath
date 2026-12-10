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

    /// <summary>Hands this start's text to the running program. False when it could not be reached (the first start may still be starting).</summary>
    public bool Send(string text, int timeoutMs = 4000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            var bytes = Encoding.UTF8.GetBytes(text.Length > MaxBytes ? text[..MaxBytes] : text);
            client.Write(bytes, 0, Math.Min(bytes.Length, MaxBytes));
            client.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts listening; <paramref name="received"/> is called with each text a later start sends (one per start).</summary>
    public void Listen(Action<string> received)
    {
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    var buffer = new byte[MaxBytes + 1];
                    var read = 0;
                    int n;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    while (read < buffer.Length && (n = await server.ReadAsync(buffer.AsMemory(read), timeout.Token).ConfigureAwait(false)) > 0)
                    {
                        read += n;
                    }
                    received(read > MaxBytes ? "" : Encoding.UTF8.GetString(buffer, 0, read));
                }
                catch (OperationCanceledException)
                {
                    // Stopping, or a sender that stalled: the next one is waited for.
                }
                catch (IOException)
                {
                }
            }
        });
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
