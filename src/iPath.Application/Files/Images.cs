using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Files;

// What an image endpoint sends. ContentType: the stored type (from the allow-list), the thumbnail type, or the
// placeholder's; never derived from a file name. IsPlaceholder: the original is missing or unreadable.
public sealed record ImageFile(Stream Content, string ContentType, bool IsPlaceholder);

public sealed record StoredFile(CaseImage File, CaseDocumentKind Kind);

// The access check is the case's, every time: an image of a case the caller may not see answers 404, like an unknown id.
internal static class VisibleImages
{
    public static readonly IReadOnlyCollection<CaseDocumentKind> Images = [CaseDocumentKind.Image];

    public static readonly IReadOnlyCollection<CaseDocumentKind> Thumbnailed = [CaseDocumentKind.Image, CaseDocumentKind.Wsi];

    public static readonly IReadOnlyCollection<CaseDocumentKind> Slides = [CaseDocumentKind.Wsi];

    public static readonly IReadOnlyCollection<CaseDocumentKind> Downloadable = [CaseDocumentKind.Image, CaseDocumentKind.Wsi, CaseDocumentKind.File];

    // The file row and the kind of its document, for a case the caller sees. Only the kinds in `kinds` are found, so an
    // image endpoint never opens a File and a download never opens an external slide.
    public static Task<StoredFile?> FindAsync(
        IAppDbContext db,
        Actor actor,
        Guid imageId,
        IReadOnlyCollection<CaseDocumentKind> kinds,
        CancellationToken ct) =>
        FindAsync(db, ContentAccess.ViewableCases(db, actor).Select(c => c.Id), imageId, kinds, ct);

    // The same lookup for any set of cases the caller already has a right to: the actor's visible cases, or the one case a
    // room presents (RoomAccess).
    public static async Task<StoredFile?> FindAsync(
        IAppDbContext db,
        IQueryable<Guid> cases,
        Guid imageId,
        IReadOnlyCollection<CaseDocumentKind> kinds,
        CancellationToken ct)
    {
        var found = await db.CaseImages.AsNoTracking()
            .Where(i => i.Id == imageId && cases.Contains(i.CaseId))
            .Join(db.CaseDocuments, i => i.Id, d => d.Id, (i, d) => new StoredFile(i, d.Kind))
            .SingleOrDefaultAsync(ct);
        return found is not null && kinds.Contains(found.Kind) ? found : null;
    }

    public static ImageFile Placeholder(IImagePlaceholder placeholder) =>
        new(new MemoryStream(placeholder.Png.ToArray(), writable: false), IImagePlaceholder.ContentType, IsPlaceholder: true);
}

public sealed record GetImageOriginal(Guid ImageId) : IQuery<Result<ImageFile, Error>>;

public static class GetImageOriginalHandler
{
    public static async Task<Result<ImageFile, Error>> Handle(
        GetImageOriginal query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IBlobStorage blobs,
        IImagePlaceholder placeholder,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = await VisibleImages.FindAsync(db, actor.Value, query.ImageId, VisibleImages.Images, ct);
        if (found is null)
        {
            return CaseErrors.ImageNotFound;
        }

        return await ImageServing.OriginalAsync(found, blobs, placeholder, ct);
    }
}

// What an image endpoint sends once the access check has found the file: shared by the case routes and the room routes.
internal static class ImageServing
{
    public static async Task<ImageFile> OriginalAsync(StoredFile found, IBlobStorage blobs, IImagePlaceholder placeholder, CancellationToken ct)
    {
        var image = found.File;
        if (!image.HasServableOriginal)
        {
            return VisibleImages.Placeholder(placeholder);
        }

        var content = await blobs.OpenReadAsync(image.StorageProfileId, image.BlobKey, ct);
        if (content is null)
        {
            return VisibleImages.Placeholder(placeholder);
        }

        // Rows are written only through CaseImage.Create; checked again here because the type goes straight into the
        // response header.
        return CaseImage.AllowedContentTypes.Contains(image.ContentType)
            ? new ImageFile(content, image.ContentType, IsPlaceholder: false)
            : new ImageFile(content, "application/octet-stream", IsPlaceholder: false);
    }

    public static async Task<ImageFile> ThumbnailAsync(StoredFile found, ThumbnailSize size, IThumbnails thumbnails, IImagePlaceholder placeholder, CancellationToken ct)
    {
        var image = found.File;
        if (!image.HasServableOriginal)
        {
            return VisibleImages.Placeholder(placeholder);
        }

        var content = await thumbnails.OpenAsync(image.Id, found.Kind, image.StorageProfileId, image.BlobKey, image.ContentType, size, ct);
        return content is null
            ? VisibleImages.Placeholder(placeholder)
            : new ImageFile(content, IThumbnails.ContentType, IsPlaceholder: false);
    }
}

// Size: "small", "medium" or "large".
public sealed record GetImageThumbnail(Guid ImageId, string? Size) : IQuery<Result<ImageFile, Error>>;

public static class GetImageThumbnailHandler
{
    public static async Task<Result<ImageFile, Error>> Handle(
        GetImageThumbnail query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IThumbnails thumbnails,
        IImagePlaceholder placeholder,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (ThumbnailSizes.Parse(query.Size) is not { } size)
        {
            return CaseErrors.UnknownThumbnailSize;
        }

        var found = await VisibleImages.FindAsync(db, actor.Value, query.ImageId, VisibleImages.Thumbnailed, ct);
        if (found is null)
        {
            return CaseErrors.ImageNotFound;
        }

        return await ImageServing.ThumbnailAsync(found, size, thumbnails, placeholder, ct);
    }
}

// A file sent as a download only (F1). ContentType is from CaseImage.DownloadContentTypes or the neutral type, never a
// type from a name or a request; FileName is the cleaned original name.
public sealed record FileDownload(Stream Content, string ContentType, string FileName, long Size, string ETag);

// PdfPreview (REVIEW3, R19): the file is wanted for the UI's inline preview, which only a PDF has: the stored type must be application/pdf and the
// first bytes must be "%PDF-" (a legacy file's stored type was never read from its bytes). Anything else is "not found" for this address.
public sealed record GetCaseFile(Guid FileId, bool PdfPreview = false) : IQuery<Result<FileDownload, Error>>;

public static class GetCaseFileHandler
{
    public const string PdfContentType = "application/pdf";

    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();

    // A PDF by its stored type and by its first bytes. A stream that cannot seek is not previewed (the read position could not be put back).
    private static async Task<bool> IsPdfAsync(CaseImage file, Stream content, CancellationToken ct)
    {
        if (file.ContentType != PdfContentType || !content.CanSeek)
        {
            return false;
        }

        var head = new byte[PdfSignature.Length];
        var read = await content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        content.Position = 0;
        return read == head.Length && head.AsSpan().SequenceEqual(PdfSignature);
    }

    public static async Task<Result<FileDownload, Error>> Handle(
        GetCaseFile query,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IAppDbContext db,
        IBlobStorage blobs,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // A paired device reads slides (the viewer's pyramid TIFF by range), not the case's other attachments or originals (MOB2 review 5).
        var kinds = currentUser.DeviceId is null ? VisibleImages.Downloadable : VisibleImages.Slides;
        var found = await VisibleImages.FindAsync(db, actor.Value, query.FileId, kinds, ct);
        if (found is null)
        {
            return CaseErrors.FileNotFound;
        }

        var file = found.File;
        if (!file.HasServableOriginal)
        {
            return CaseErrors.FileNotFound;
        }

        var content = await blobs.OpenReadAsync(file.StorageProfileId, file.BlobKey, ct);
        if (content is null)
        {
            return CaseErrors.FileNotFound;
        }

        if (query.PdfPreview && !await IsPdfAsync(file, content, ct))
        {
            await content.DisposeAsync();
            return CaseErrors.FileNotFound;
        }

        var type = query.PdfPreview ? PdfContentType : CaseImage.DownloadContentTypes.Contains(file.ContentType) ? file.ContentType : CaseImage.NeutralContentType;
        // Rows written before F1 (the legacy import) were never cleaned; a CR, LF or control character would break the header.
        return new FileDownload(content, type, CaseImage.CleanFileName(file.OriginalFileName) ?? "download", file.Size, DziHandlers.ETagOf(file));
    }
}
