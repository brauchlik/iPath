using iPath.Application.Files;
using iPath.Domain.Cases;

namespace iPath.Application.CaseAssist;

// The stored image a request names; Content type and key decide how the thumbnail is made (IThumbnails).
public sealed record AssistImageSource(Guid ImageId, CaseDocumentKind Kind, string StorageProfileId, string BlobKey, string ContentType);

// The image sent to a model: the cached "large" thumbnail, cut to the edge in Ai:ImageEdge, JPEG, all metadata removed. In memory only.
// Null when the original is missing or unreadable.
public interface IAssistImages
{
    Task<ReadOnlyMemory<byte>?> PrepareAsync(AssistImageSource image, int edge, CancellationToken ct);
}

// One audit entry per model call and per refusal before a call. No text, no codes, no answers, no image data.
public sealed record AssistAuditEntry(
    Guid GroupId,
    string? Step,
    string Provider,
    string? Model,
    string? ModelVersion,
    string PromptVersion,
    bool External,
    int InputTokens,
    int OutputTokens,
    int Images,
    long Ms,
    string Outcome,
    int KeptAnswers,
    bool KeptSite,
    bool KeptForm,
    int Dropped,
    IReadOnlyDictionary<string, int>? LeakHits);

// Written in a scope of its own, so a request that fails is still recorded (like the API token entries).
public interface ICaseAssistAudit
{
    Task WriteAsync(Guid userId, Guid caseId, AssistAuditEntry entry);
}
