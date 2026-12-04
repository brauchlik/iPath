using iPath.Domain.Common;

namespace iPath.Application.Abstractions;

// X7 (H1): an upload's file part. Refusal: the body has no file part, or a form the endpoint will not read further.
public sealed record UploadedFile(string? FileName, Stream? Body, Error? Refusal);

// How a handler reads the upload's body. A handler calls it only after the caller is known to be allowed, so a caller without
// the right gets its 403 or 404 before a single byte of the body is read.
public delegate Task<UploadedFile> ReadUpload(CancellationToken ct);
