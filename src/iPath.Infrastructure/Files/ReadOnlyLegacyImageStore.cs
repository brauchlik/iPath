using iPath.Application.Files;
using iPath.Domain.Cases;

namespace iPath.Infrastructure.Files;

// The adapter of the old images on the read-only share (IMG1): the same folder store as every file-system profile, but
// every write and delete is refused here, in code. A read is only of a canonical legacy key (LegacyImageKeys), never of a
// stored string, and never through a symbolic link or reparse point below the share's root.
public sealed class ReadOnlyLegacyImageStore(FileSystemProfile profile) : IBlobStore
{
    private readonly LocalFolderBlobStore _folder = new(profile, LegacyImageKeys.FileSuffix);

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        if (!LegacyImageKeys.TryParse(key, out var id))
        {
            return null;
        }

        var canonical = LegacyImageKeys.KeyOf(id);
        if (!IsRegularFileBelowRoot(_folder.PathOf(canonical)))
        {
            return null;
        }

        // An I/O error's message carries the full path: opening reads as a missing file, and a failure while reading is rethrown
        // without the message, so the share's path never reaches a log or a response.
        try
        {
            return await _folder.OpenReadAsync(canonical, ct) is { } file ? new PathFreeStream(file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct) =>
        throw new NotSupportedException("The legacy image share is read-only.");

    public Task DeleteAsync(string key, CancellationToken ct) =>
        throw new NotSupportedException("The legacy image share is read-only.");

    public static bool IsRegularFileBelowRoot(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists
                && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && file.Directory is { } directory
                && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class PathFreeStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => inner.CanSeek;

        public override bool CanWrite => false;

        public override long Length => Guarded(() => inner.Length);

        public override long Position
        {
            get => inner.Position;
            set => Guarded(() => inner.Position = value);
        }

        public override int Read(byte[] buffer, int offset, int count) => Guarded(() => inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                return await inner.ReadAsync(buffer, cancellationToken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw Failure();
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => Guarded(() => inner.Seek(offset, origin));

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException("The legacy image share is read-only.");

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The legacy image share is read-only.");

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            await base.DisposeAsync();
        }

        private static T Guarded<T>(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw Failure();
            }
        }

        private static IOException Failure() => new("A legacy image could not be read.");
    }
}
