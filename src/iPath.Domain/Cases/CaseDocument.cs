using System.Text;
using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// Stored by name, so later kinds (File, Textslide) are added without touching existing rows.
public enum CaseDocumentKind
{
    Image,
    Folder,

    // A whole-slide image on another server, opened there (legacy "dotslide", decision 31 §3).
    ExternalSlide,

    // A whole-slide image stored here (F1): a pyramid TIFF or SVS, or a .dzi.zip. Its file is a CaseImage row like an
    // image's; it is never served inline, only as a download and as a thumbnail.
    Wsi,

    // Any other uploaded file (F1): served as a download only.
    File,
}

public enum CaptionReimport
{
    Unchanged,
    Filled,
    Overwritten,
}

public sealed record DocumentMetadata
{
    public string? Title { get; init; }

    public string? Description { get; init; }

    public string? Stain { get; init; }

    public string? Url { get; init; }

    public string? Host { get; init; }

    public string? Magnification { get; init; }
}

// One node of a case's document tree. ParentId null: at the case's root; otherwise a Folder of the same case. Siblings
// are ordered by SortOrder (then id). An Image node has a CaseImage row with the same id holding the file; a Folder has a
// title and an optional description. Nodes are never moved, so a parent always exists before its children and the
// tree has no cycles.
public sealed class CaseDocument : AuditableEntity
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 10_000;
    public const int StainMaxLength = 100;
    public const int MagnificationMaxLength = 50;
    public const int UrlMaxLength = 2_000;
    public const int HostMaxLength = 255;

    private CaseDocument(Guid id, Guid caseId, Guid? parentId, int sortOrder, CaseDocumentKind kind, int? legacyId) : base(id)
    {
        CaseId = caseId;
        ParentId = parentId;
        SortOrder = sortOrder;
        Kind = kind;
        LegacyId = legacyId;
    }

    public Guid CaseId { get; private set; }

    public Guid? ParentId { get; private set; }

    public int SortOrder { get; private set; }

    public CaseDocumentKind Kind { get; private set; }

    // The content fields live in one json column (Metadata); the properties below read and write through it.
    public DocumentMetadata Metadata { get; private set; } = new();

    // Folders (always), external slides and stored files (optional; a stored file shows its name without one).
    public string? Title
    {
        get => Metadata.Title;
        private set => Metadata = Metadata with { Title = value };
    }

    // Folders and stored files (optional).
    public string? Description
    {
        get => Metadata.Description;
        private set => Metadata = Metadata with { Description = value };
    }

    // Stored files only: the stain, set by hand in "Edit image"; the import never writes or clears it.
    public string? Stain
    {
        get => Metadata.Stain;
        private set => Metadata = Metadata with { Stain = value };
    }

    // External slides only: an absolute http(s) address and its host, kept apart so the UI never parses the address.
    public string? Url
    {
        get => Metadata.Url;
        private set => Metadata = Metadata with { Url = value };
    }

    public string? Host
    {
        get => Metadata.Host;
        private set => Metadata = Metadata with { Host = value };
    }

    // Stored images: the legacy objective magnification as the old iPath kept it ("40", "100x", "."), text; only the import writes it.
    public string? Magnification
    {
        get => Metadata.Magnification;
        private set => Metadata = Metadata with { Magnification = value };
    }

    // The object's id in the old iPath (the import); unique.
    public int? LegacyId { get; private set; }

    public static Result<CaseDocument, Error> Folder(
        Guid id,
        Guid caseId,
        CaseDocument? parent,
        int sortOrder,
        string? title,
        string? description,
        int? legacyId)
    {
        var valid = ValidFolder(title, description);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var placed = Place(caseId, parent, sortOrder);
        if (placed.IsFailure)
        {
            return placed.Error;
        }

        return new CaseDocument(id, caseId, parent?.Id, sortOrder, CaseDocumentKind.Folder, legacyId)
        {
            Title = valid.Value.Title,
            Description = valid.Value.Description,
        };
    }

    public static Result<CaseDocument, Error> Image(Guid id, Guid caseId, CaseDocument? parent, int sortOrder, int? legacyId) =>
        StoredFile(CaseDocumentKind.Image, id, caseId, parent, sortOrder, legacyId);

    // A node with a CaseImage row behind it: an Image, a Wsi or a File.
    public static Result<CaseDocument, Error> StoredFile(CaseDocumentKind kind, Guid id, Guid caseId, CaseDocument? parent, int sortOrder, int? legacyId)
    {
        if (kind is not (CaseDocumentKind.Image or CaseDocumentKind.Wsi or CaseDocumentKind.File))
        {
            return CaseErrors.DocumentInvalid;
        }

        var placed = Place(caseId, parent, sortOrder);
        return placed.IsFailure ? placed.Error : new CaseDocument(id, caseId, parent?.Id, sortOrder, kind, legacyId);
    }

    public static Result<CaseDocument, Error> ExternalSlide(Guid id, Guid caseId, CaseDocument? parent, int sortOrder, string? title, string? url, int? legacyId)
    {
        var valid = ValidSlide(title, url);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var placed = Place(caseId, parent, sortOrder);
        if (placed.IsFailure)
        {
            return placed.Error;
        }

        return new CaseDocument(id, caseId, parent?.Id, sortOrder, CaseDocumentKind.ExternalSlide, legacyId)
        {
            Title = valid.Value.Title,
            Url = valid.Value.Url,
            Host = valid.Value.Host,
        };
    }

    // An absolute http or https address with a host; anything else (other schemes, relative, spaces) is refused.
    public static bool TryParseSlideUrl(string? url, out Uri uri)
    {
        uri = null!;
        var trimmed = url?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > UrlMaxLength || trimmed.Any(char.IsWhiteSpace)
            || !Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(parsed.Host) || parsed.Host.Length > HostMaxLength)
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    // The import's update of an external slide it wrote earlier. False: nothing changed.
    public Result<bool, Error> ReimportExternalSlide(int sortOrder, string? title, string? url)
    {
        if (Kind != CaseDocumentKind.ExternalSlide)
        {
            return CaseErrors.DocumentInvalid;
        }

        var valid = ValidSlide(title, url);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        if (SortOrder == sortOrder && Title == valid.Value.Title && Url == valid.Value.Url && Host == valid.Value.Host)
        {
            return false;
        }

        (SortOrder, Title, Url, Host) = (sortOrder, valid.Value.Title, valid.Value.Url, valid.Value.Host);
        return true;
    }

    // The import's update of a folder it wrote earlier: title, description and order; the place in the tree stays.
    public Result<Unit, Error> ReimportFolder(int sortOrder, string? title, string? description)
    {
        if (Kind != CaseDocumentKind.Folder)
        {
            return CaseErrors.DocumentNotAFolder;
        }

        var valid = ValidFolder(title, description);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        SortOrder = sortOrder;
        Title = valid.Value.Title;
        Description = valid.Value.Description;
        return Unit.Value;
    }

    public void Reorder(int sortOrder) => SortOrder = sortOrder;

    // V1a: the title, description and stain of an Image, Wsi or File, all optional (blank clears). Returns the names of the fields
    // that changed, never their values.
    public Result<IReadOnlyList<string>, Error> EditStoredFile(string? title, string? description, string? stain = null, bool keepStain = false)
    {
        if (Kind is not (CaseDocumentKind.Image or CaseDocumentKind.Wsi or CaseDocumentKind.File))
        {
            return CaseErrors.DocumentInvalid;
        }

        var cleanTitle = CleanTitle(title);
        var cleanDescription = CleanDescription(description);
        if (cleanTitle?.Length > TitleMaxLength)
        {
            return CaseErrors.DocumentTitleLength;
        }

        if (cleanDescription?.Length > DescriptionMaxLength)
        {
            return CaseErrors.DocumentDescriptionLength;
        }

        var cleanStain = keepStain || string.IsNullOrWhiteSpace(stain) ? (keepStain ? Stain : null) : DisplayText.Clean(stain);
        if (!keepStain && !string.IsNullOrWhiteSpace(stain) && string.IsNullOrEmpty(cleanStain))
        {
            return CaseErrors.DocumentStainInvalid;
        }

        if (cleanStain?.Length > StainMaxLength)
        {
            return CaseErrors.DocumentStainLength;
        }

        var changed = new List<string>();
        if (cleanStain != Stain)
        {
            changed.Add(nameof(Stain));
        }

        if (cleanTitle != Title)
        {
            changed.Add(nameof(Title));
        }

        if (cleanDescription != Description)
        {
            changed.Add(nameof(Description));
        }

        (Title, Description, Stain) = (cleanTitle, cleanDescription, cleanStain);
        return changed;
    }

    // IMP2A: the import's write of an Image's legacy caption and magnification; legacy wins, the stain is never touched.
    // Filled: only empty fields changed; Overwritten: a field that held a value now holds another (or none).
    public Result<CaptionReimport, Error> ReimportCaption(string? title, string? description, string? magnification = null)
    {
        if (Kind is not (CaseDocumentKind.Image or CaseDocumentKind.Wsi))
        {
            return CaseErrors.DocumentInvalid;
        }

        var cleanTitle = CleanTitle(title);
        var cleanDescription = CleanDescription(description);
        if (cleanTitle?.Length > TitleMaxLength)
        {
            return CaseErrors.DocumentTitleLength;
        }

        if (cleanDescription?.Length > DescriptionMaxLength)
        {
            return CaseErrors.DocumentDescriptionLength;
        }

        var cleanMagnification = string.IsNullOrEmpty(DisplayText.Clean(magnification)) ? null : DisplayText.Clean(magnification);
        if (cleanMagnification?.Length > MagnificationMaxLength)
        {
            return CaseErrors.DocumentMagnificationLength;
        }

        if (cleanTitle == Title && cleanDescription == Description && cleanMagnification == Magnification)
        {
            return CaptionReimport.Unchanged;
        }

        var overwritten = (cleanTitle != Title && Title is not null)
            || (cleanDescription != Description && Description is not null)
            || (cleanMagnification != Magnification && Magnification is not null);
        (Title, Description, Magnification) = (cleanTitle, cleanDescription, cleanMagnification);
        return overwritten ? CaptionReimport.Overwritten : CaptionReimport.Filled;
    }

    private static string? CleanTitle(string? title) => string.IsNullOrWhiteSpace(title) ? null : title.Trim().Normalize(NormalizationForm.FormC);

    private static string? CleanDescription(string? description) => string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    // F1: an Image of a pyramid TIFF or a File that is a .dzi.zip becomes a Wsi (the command-line reclassification).
    public Result<Unit, Error> ReclassifyAsWsi()
    {
        if (Kind is not (CaseDocumentKind.Image or CaseDocumentKind.File))
        {
            return CaseErrors.DocumentInvalid;
        }

        Kind = CaseDocumentKind.Wsi;
        return Unit.Value;
    }

    private static Result<Unit, Error> Place(Guid caseId, CaseDocument? parent, int sortOrder)
    {
        if (sortOrder < 0)
        {
            return CaseErrors.DocumentInvalid;
        }

        return parent is null || (parent.Kind == CaseDocumentKind.Folder && parent.CaseId == caseId)
            ? Unit.Value
            : CaseErrors.ParentNotAFolderOfTheCase;
    }

    private static Result<(string? Title, string Url, string Host), Error> ValidSlide(string? title, string? url)
    {
        if (!TryParseSlideUrl(url, out var uri))
        {
            return CaseErrors.SlideUrlInvalid;
        }

        var cleanTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim().Normalize(NormalizationForm.FormC);
        if (cleanTitle?.Length > TitleMaxLength)
        {
            return CaseErrors.FolderTitleInvalid;
        }

        return (cleanTitle, uri.AbsoluteUri, uri.IdnHost);
    }

    private static Result<(string Title, string? Description), Error> ValidFolder(string? title, string? description)
    {
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim().Normalize(NormalizationForm.FormC);
        if (cleanTitle is null || cleanTitle.Length > TitleMaxLength)
        {
            return CaseErrors.FolderTitleInvalid;
        }

        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        return cleanDescription?.Length > DescriptionMaxLength ? CaseErrors.FolderDescriptionLength : (cleanTitle, cleanDescription);
    }
}

// The order rules of the tree, in one place: the API's flattened image list and the cover of the list and the details.
public static class CaseDocumentTree
{
    // Depth-first, pre-order: each node, then its children; siblings by SortOrder, then id.
    public static IReadOnlyList<CaseDocument> DepthFirst(IEnumerable<CaseDocument> documents)
    {
        var children = documents.ToLookup(d => d.ParentId);
        var ordered = new List<CaseDocument>();
        void Visit(Guid? parentId)
        {
            foreach (var child in Siblings(children[parentId]))
            {
                ordered.Add(child);
                Visit(child.Id);
            }
        }

        Visit(null);
        return ordered;
    }

    // The first image at the root; else the first image found depth-first; null without images.
    public static Guid? Cover(IEnumerable<CaseDocument> documents)
    {
        var all = documents.ToList();
        var atRoot = Siblings(all.Where(d => d.ParentId is null)).FirstOrDefault(d => d.Kind == CaseDocumentKind.Image);
        return atRoot?.Id ?? DepthFirst(all).FirstOrDefault(d => d.Kind == CaseDocumentKind.Image)?.Id;
    }

    private static IEnumerable<CaseDocument> Siblings(IEnumerable<CaseDocument> siblings) =>
        siblings.OrderBy(d => d.SortOrder).ThenBy(d => d.Id);
}
