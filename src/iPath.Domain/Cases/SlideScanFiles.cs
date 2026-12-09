namespace iPath.Domain.Cases;

// WSI2b: MRXS (3DHISTECH) and VSI (Olympus) scans are not TIFF-based, so the app stores them as plain files and shows no slide for them. They still count as slide scans for the community's
// Slide Scan upload switch, by file type: the extension of the file name, or a zip that holds their data (the folder of an MRXS has Slidedat.ini and .dat files, that of a VSI has .ets frames).
// A loose .dat, .ini or .ets file is too generic and not gated. Names only; no content is looked at.
public static class SlideScanFiles
{
    public static bool IsScannerFileName(string? fileName) =>
        fileName is not null && (fileName.EndsWith(".mrxs", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".vsi", StringComparison.OrdinalIgnoreCase));

    // An entry name of a zip (any folder depth, '/' or '\').
    public static bool IsScannerDataEntry(string entryName)
    {
        var name = entryName.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        var leaf = slash < 0 ? name : name[(slash + 1)..];
        return IsScannerFileName(leaf)
            || string.Equals(leaf, "Slidedat.ini", StringComparison.OrdinalIgnoreCase)
            || leaf.EndsWith(".ets", StringComparison.OrdinalIgnoreCase);
    }
}
