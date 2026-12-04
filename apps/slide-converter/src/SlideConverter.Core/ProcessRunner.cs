using System.Diagnostics;
using System.Text;

namespace SlideConverter;

public sealed record ProcessSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null,
    TimeSpan? Timeout = null,
    // Variables taken out of the inherited environment (after Environment is applied).
    IReadOnlyCollection<string>? RemoveEnvironment = null);

public sealed record RunResult(int ExitCode, bool Cancelled, bool TimedOut, IReadOnlyList<string> Tail, bool StartFailed = false)
{
    public bool Success => !Cancelled && !TimedOut && !StartFailed && ExitCode == 0;
}

public interface IProcessRunner
{
    /// <summary>Runs one program. Every output line (stdout and stderr; a carriage return also ends a line, as progress meters use it) goes to <paramref name="onLine"/>.</summary>
    Task<RunResult> RunAsync(ProcessSpec spec, Action<string>? onLine, CancellationToken cancel);
}

public sealed class ProcessRunner : IProcessRunner
{
    private const int TailLines = 40;

    public async Task<RunResult> RunAsync(ProcessSpec spec, Action<string>? onLine, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(spec.FileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in spec.Arguments)
        {
            info.ArgumentList.Add(arg);
        }
        if (spec.WorkingDirectory is not null)
        {
            info.WorkingDirectory = spec.WorkingDirectory;
        }
        if (spec.Environment is not null)
        {
            foreach (var (key, value) in spec.Environment)
            {
                info.Environment[key] = value;
            }
        }

        foreach (var name in spec.RemoveEnvironment ?? [])
        {
            info.Environment.Remove(name);
        }

        var tail = new Queue<string>();
        var gate = new object();
        void Line(string line)
        {
            lock (gate)
            {
                tail.Enqueue(line);
                while (tail.Count > TailLines)
                {
                    tail.Dequeue();
                }
                onLine?.Invoke(line);
            }
        }

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new RunResult(-1, false, false, [e.GetType().Name], StartFailed: true);
        }
        ProcessJob.TryAssign(process);
        process.StandardInput.Close();

        using var timeout = new CancellationTokenSource();
        if (spec.Timeout is { } limit)
        {
            timeout.CancelAfter(limit);
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);

        var readers = Task.WhenAll(Pump(process.StandardOutput, Line), Pump(process.StandardError, Line));
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
        }
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await readers.ConfigureAwait(false);

        var timedOut = timeout.IsCancellationRequested && !cancel.IsCancellationRequested;
        var cancelled = cancel.IsCancellationRequested;
        List<string> snapshot;
        lock (gate)
        {
            snapshot = [.. tail];
        }
        return new RunResult(process.ExitCode, cancelled, timedOut, snapshot);
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Already gone, or a child that could not be killed (access denied): the wait that follows decides what happens.
        }
    }

    private static async Task Pump(StreamReader reader, Action<string> onLine)
    {
        var sb = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch is '\r' or '\n')
                {
                    if (sb.Length > 0)
                    {
                        onLine(sb.ToString());
                        sb.Clear();
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
        }
        if (sb.Length > 0)
        {
            onLine(sb.ToString());
        }
    }
}
