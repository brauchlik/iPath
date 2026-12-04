using iPath.Application.Abstractions;
using iPath.Domain.Common;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace iPath.Api.Http;

public static class MultipartUpload
{
    // The multipart reader's read buffer; its default of 4 KiB would make a multi-gigabyte upload crawl.
    private const int MultipartBufferBytes = 64 * 1024;

    // What an upload reads of non-file parts before the first file part.
    private const int MaxFormFields = 8;
    private const int MaxFormFieldBytes = 64 * 1024;

    // The first file part of a multipart/form-data body, read as a stream (never buffered): its file name as the client
    // sent it (only stored for display) and its body. Refusal: no file part (fileRequired), or more form fields before the
    // first file than the small budget above allows (formInvalid). X7: handed to the handler as ReadUpload, which calls it only
    // after its access checks.
    public static ReadUpload Reader(HttpRequest request, Error fileRequired, Error formInvalid) =>
        ct => FirstFileAsync(request, fileRequired, formInvalid, ct);

    private static async Task<UploadedFile> FirstFileAsync(
        HttpRequest request,
        Error fileRequired,
        Error formInvalid,
        CancellationToken ct)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 } boundary)
        {
            return new UploadedFile(null, null, fileRequired);
        }

        var reader = new MultipartReader(boundary, request.Body, MultipartBufferBytes);
        var fields = 0;
        var fieldBytes = 0L;
        while (await reader.ReadNextSectionAsync(ct) is { } section)
        {
            if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                && disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
                && (disposition.FileNameStar.HasValue || disposition.FileName.HasValue))
            {
                var name = disposition.FileNameStar.HasValue ? disposition.FileNameStar : HeaderUtilities.RemoveQuotes(disposition.FileName);
                return new UploadedFile(name.Value, section.Body, null);
            }

            var chunk = new byte[4096];
            int read;
            while ((read = await section.Body.ReadAsync(chunk, ct)) > 0)
            {
                fieldBytes += read;
                if (fieldBytes > MaxFormFieldBytes)
                {
                    return new UploadedFile(null, null, formInvalid);
                }
            }

            if (++fields > MaxFormFields)
            {
                return new UploadedFile(null, null, formInvalid);
            }
        }

        return new UploadedFile(null, null, fileRequired);
    }
}
