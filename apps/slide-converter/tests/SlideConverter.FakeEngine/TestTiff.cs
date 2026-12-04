using System.Text;

namespace SlideConverter.Testing;

/// <summary>Writes small TIFF files with a page directory only (no real pixels): enough for the check step.</summary>
public static class TestTiff
{
    public sealed record Page(long Width, long Height, bool Tiled = true, int Compression = 7, string? Description = null, string? Software = null, int[]? ExtraTags = null);

    /// <summary>A valid pyramid as libvips writes it: tiled JPEG pages, each half the one before, no text tags.</summary>
    public static IReadOnlyList<Page> Pyramid(long width, long height)
    {
        var pages = new List<Page>();
        while (true)
        {
            pages.Add(new Page(width, height));
            if (width <= 256 && height <= 256)
            {
                break;
            }
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
        return pages;
    }

    public static void Write(string path, IReadOnlyList<Page> pages, bool bigTiff = true, bool bigEndian = false)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        Write(stream, pages, bigTiff, bigEndian);
    }

    public static void Write(Stream stream, IReadOnlyList<Page> pages, bool bigTiff = true, bool bigEndian = false)
    {
        var headerSize = bigTiff ? 16 : 8;
        var buffer = new MemoryStream();
        var w = new Out(buffer, bigEndian);
        buffer.Write(bigEndian ? "MM"u8 : "II"u8);
        w.U16(bigTiff ? 43 : 42);
        if (bigTiff)
        {
            w.U16(8);
            w.U16(0);
            w.U64(headerSize);
        }
        else
        {
            w.U32(headerSize);
        }
        var entrySize = bigTiff ? 20 : 12;
        var inline = bigTiff ? 8 : 4;
        for (var p = 0; p < pages.Count; p++)
        {
            var page = pages[p];
            var entries = new List<(int Tag, int Type, long Count, long Value, byte[]? Blob)>
            {
                (256, 4, 1, page.Width, null),
                (257, 4, 1, page.Height, null),
                (259, 3, 1, page.Compression, null),
            };
            if (page.Description is not null)
            {
                var d = Encoding.UTF8.GetBytes(page.Description + "\0");
                entries.Add((270, 2, d.Length, 0, d));
            }
            if (page.Software is not null)
            {
                var d = Encoding.UTF8.GetBytes(page.Software + "\0");
                entries.Add((305, 2, d.Length, 0, d));
            }
            foreach (var extraTag in page.ExtraTags ?? [])
            {
                entries.Add((extraTag, 1, 1, 1, null));
            }
            if (page.Tiled)
            {
                entries.Add((322, 3, 1, 256, null));
                entries.Add((323, 3, 1, 256, null));
                entries.Add((324, 4, 1, 8, null));
                entries.Add((325, 4, 1, 4, null));
            }
            else
            {
                entries.Add((273, 4, 1, 8, null));
                entries.Add((278, 3, 1, 16, null));
                entries.Add((279, 4, 1, 4, null));
            }
            entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));

            var ifdStart = buffer.Position;
            var ifdSize = (bigTiff ? 8 : 2) + (entries.Count * entrySize) + (bigTiff ? 8 : 4);
            var extra = ifdStart + ifdSize;
            var blobs = new MemoryStream();
            if (bigTiff)
            {
                w.U64(entries.Count);
            }
            else
            {
                w.U16(entries.Count);
            }
            foreach (var (tag, type, count, value, blob) in entries)
            {
                w.U16(tag);
                w.U16(type);
                if (bigTiff)
                {
                    w.U64(count);
                }
                else
                {
                    w.U32(count);
                }
                if (blob is not null && blob.Length > inline)
                {
                    var at = extra + blobs.Length;
                    if (bigTiff)
                    {
                        w.U64(at);
                    }
                    else
                    {
                        w.U32(at);
                    }
                    blobs.Write(blob);
                }
                else if (blob is not null)
                {
                    var padded = new byte[inline];
                    blob.CopyTo(padded, 0);
                    buffer.Write(padded);
                }
                else
                {
                    var slot = new MemoryStream();
                    var sw = new Out(slot, bigEndian);
                    if (type == 3)
                    {
                        sw.U16(value);
                    }
                    else
                    {
                        sw.U32(value);
                    }
                    var padded = new byte[inline];
                    slot.ToArray().CopyTo(padded, 0);
                    buffer.Write(padded);
                }
            }
            var next = p == pages.Count - 1 ? 0 : extra + blobs.Length;
            if (bigTiff)
            {
                w.U64(next);
            }
            else
            {
                w.U32(next);
            }
            buffer.Write(blobs.ToArray());
        }
        buffer.Position = 0;
        buffer.CopyTo(stream);
    }

    private sealed class Out(Stream s, bool big)
    {
        public void U16(long v) => Put(v, 2);
        public void U32(long v) => Put(v, 4);
        public void U64(long v) => Put(v, 8);

        private void Put(long v, int bytes)
        {
            var b = new byte[bytes];
            for (var i = 0; i < bytes; i++)
            {
                b[big ? bytes - 1 - i : i] = (byte)(v >> (8 * i));
            }
            s.Write(b);
        }
    }
}
