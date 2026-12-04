namespace iPath.Application.UploadLinks;

public sealed class UploadLinkEndedException() : IOException("The upload link ended while the file was arriving.");

// UPLINK1: the body of an upload that came in with a link, watched while it streams. Every `everyBytes` bytes, or every `everyTime`, whichever comes first, `stillValid` is asked
// (the link is not revoked or expired, its creator may still add files to the case); when it says no the read throws UploadLinkEndedException, so a multi-GB slide of a link that was
// revoked stops at once, the partial file is removed by the store, and the request ends and gives its upload slot back. Reads only; the checks run between two reads of one request, never in parallel.
public sealed class LinkWatchStream(Stream inner, Func<CancellationToken, Task<bool>> stillValid, long everyBytes, TimeSpan everyTime, TimeProvider time) : Stream
{
    private long _sinceCheck;
    private long _lastCheck = time.GetTimestamp();

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        _sinceCheck += read;
        if (read > 0 && (_sinceCheck >= everyBytes || time.GetElapsedTime(_lastCheck) >= everyTime))
        {
            _sinceCheck = 0;
            _lastCheck = time.GetTimestamp();
            if (!await stillValid(cancellationToken))
            {
                throw new UploadLinkEndedException();
            }
        }

        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
