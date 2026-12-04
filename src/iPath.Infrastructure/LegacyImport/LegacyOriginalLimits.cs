using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.LegacyImport;

// "LegacyImport:Originals": the hard cap and the time limit for copying one original from the migration store. Beyond
// either, the image serves the placeholder and the run counts it (TooLarge, Timeout); a later run tries again.
public sealed record LegacyOriginalLimits(long MaxBytes, TimeSpan Timeout)
{
    public const string SectionName = "LegacyImport:Originals";
    public const long DefaultMaxBytes = 200L * 1024 * 1024;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    public static LegacyOriginalLimits FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var limits = new LegacyOriginalLimits(section.GetValue("MaxBytes", DefaultMaxBytes), section.GetValue("Timeout", DefaultTimeout));
        return limits is { MaxBytes: > 0 } && limits.Timeout > TimeSpan.Zero
            ? limits
            : throw new InvalidOperationException($"'{SectionName}:MaxBytes' and ':Timeout' must be positive.");
    }
}

// The original was larger than LegacyOriginalLimits.MaxBytes.
public sealed class LegacyOriginalTooLargeException() : IOException("The legacy original is larger than the configured cap.");

// Reading the legacy source failed (as opposed to writing the copy, which fails the batch).
public sealed class LegacySourceReadException(Exception inner) : IOException("The legacy original could not be read.", inner)
{
    public string SourceType => InnerException!.GetType().Name;
}

// The source stream as the blob store reads it: at most maxBytes, and read failures told apart from write failures.
public sealed class LegacySourceStream(Stream inner, long maxBytes) : Stream
{
    private long _read;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _read;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        CheckDeclaredLength();
        int read;
        try
        {
            read = inner.Read(buffer, offset, count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new LegacySourceReadException(ex);
        }

        return Counted(read);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        CheckDeclaredLength();
        int read;
        try
        {
            read = await inner.ReadAsync(buffer, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new LegacySourceReadException(ex);
        }

        return Counted(read);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    // A source that says how long it is fails before anything is copied.
    private void CheckDeclaredLength()
    {
        if (_read == 0 && inner.CanSeek && inner.Length > maxBytes)
        {
            throw new LegacyOriginalTooLargeException();
        }
    }

    private int Counted(int read)
    {
        _read += read;
        return _read > maxBytes ? throw new LegacyOriginalTooLargeException() : read;
    }
}
