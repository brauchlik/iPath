using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Application.Files;

// A tile as stored: the bytes of one jpg, jpeg or webp entry of a .dzi.zip. ContentType comes from the bytes (JPEG or
// WebP), never from a name or a request.
public sealed record DziTile(byte[] Bytes, string ContentType);

// The slide side of a stored .dzi.zip (V1a; doc 31 §3): the descriptor and the raw tiles, read by byte range from the stored
// zip. The zip's central directory is read once per file and kept in a bounded cache.
public interface IDziSlides
{
    // The descriptor rewritten so that OpenSeadragon asks for its tiles at tilesUrl; null when the file is not a .dzi.zip.
    Task<string?> DescriptorAsync(CaseImage file, string tilesUrl, CancellationToken ct);

    // Null when the file has no such tile, the tile has another extension than asked, or its bytes are neither JPEG nor WebP.
    Task<DziTile?> TileAsync(CaseImage file, DziTileAddress address, CancellationToken ct);

    // Drops the cached directory of a deleted file.
    void Forget(Guid fileId);
}

public sealed record DziTileAddress(int Level, int Column, int Row, string Extension);

// Level, column and row are canonical decimal numbers; the extension is one of the three tile types. Anything else is
// not an address, so the numbers never reach a name or a path.
public static class DziTileAddresses
{
    public const int MaxNumberDigits = 6;

    public static DziTileAddress? Parse(string? level, string? tile)
    {
        if (!TryNumber(level, out var l) || tile is null)
        {
            return null;
        }

        var name = tile.AsSpan();
        var dot = name.LastIndexOf('.');
        var underscore = name.IndexOf('_');
        if (dot < 0 || underscore < 0 || underscore > dot)
        {
            return null;
        }

        var extension = name[(dot + 1)..];
        var known = extension switch
        {
            "jpg" => "jpg",
            "jpeg" => "jpeg",
            "webp" => "webp",
            _ => null,
        };
        if (known is null || !TryNumber(name[..underscore], out var column) || !TryNumber(name[(underscore + 1)..dot], out var row))
        {
            return null;
        }

        return new DziTileAddress(l, column, row, known);
    }

    // "0", or digits without a leading zero: no sign, no space, no other digit script.
    private static bool TryNumber(ReadOnlySpan<char> text, out int number)
    {
        number = 0;
        if (text.Length is 0 or > MaxNumberDigits || (text.Length > 1 && text[0] == '0'))
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }

            number = (number * 10) + (c - '0');
        }

        return true;
    }
}

// What a slide endpoint sends. ETag: the file's SHA-256, a strong tag; the same bytes stay behind the same address.
public sealed record DziResponse(byte[] Bytes, string ContentType, string ETag);

public sealed record GetDziDescriptor(Guid FileId) : IQuery<Result<DziResponse, Error>>;

public sealed record GetDziTile(Guid FileId, string? Level, string? Tile) : IQuery<Result<DziResponse, Error>>;

public static class DziHandlers
{
    public const string DescriptorContentType = "application/xml";

    // The tiles' address as the descriptor tells OpenSeadragon: root-relative, so the browser stays on the site it is on.
    public static string TilesUrl(Guid fileId) => $"/api/files/{fileId}/dzi_files/";

    internal static string ETagOf(CaseImage file) => $"\"{file.ContentHash ?? file.Id.ToString("N")}\"";
}

public static class GetDziDescriptorHandler
{
    public static async Task<Result<DziResponse, Error>> Handle(
        GetDziDescriptor query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IDziSlides slides,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = await VisibleImages.FindAsync(db, actor.Value, query.FileId, VisibleImages.Slides, ct);
        return found is null ? CaseErrors.FileNotFound : await DziServing.DescriptorAsync(found, DziHandlers.TilesUrl(query.FileId), slides, ct);
    }
}

public static class GetDziTileHandler
{
    public static async Task<Result<DziResponse, Error>> Handle(
        GetDziTile query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IDziSlides slides,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = await VisibleImages.FindAsync(db, actor.Value, query.FileId, VisibleImages.Slides, ct);
        return found is null ? CaseErrors.FileNotFound : await DziServing.TileAsync(found, query.Level, query.Tile, slides, ct);
    }
}

// The slide answers once the access check has found the file: shared by the case routes and the room routes (which tell the
// descriptor where the room's tiles are).
internal static class DziServing
{
    public static async Task<Result<DziResponse, Error>> DescriptorAsync(StoredFile found, string tilesUrl, IDziSlides slides, CancellationToken ct) =>
        await slides.DescriptorAsync(found.File, tilesUrl, ct) is { } descriptor
            ? new DziResponse(System.Text.Encoding.UTF8.GetBytes(descriptor), DziHandlers.DescriptorContentType, DziHandlers.ETagOf(found.File))
            : CaseErrors.FileNotFound;

    public static async Task<Result<DziResponse, Error>> TileAsync(StoredFile found, string? level, string? tile, IDziSlides slides, CancellationToken ct) =>
        DziTileAddresses.Parse(level, tile) is { } address && await slides.TileAsync(found.File, address, ct) is { } bytes
            ? new DziResponse(bytes.Bytes, bytes.ContentType, DziHandlers.ETagOf(found.File))
            : CaseErrors.FileNotFound;
}
