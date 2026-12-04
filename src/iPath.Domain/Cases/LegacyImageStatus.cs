using System.Globalization;

namespace iPath.Domain.Cases;

// Where the original of an imported image stands (IMG1), stored by name. Null on an image that never came from the import.
// NotChecked: a placeholder the check pass has not looked at. OnShare: the original is on the read-only legacy share and
// served from there. Moved: the original was copied into the normal store by the move job (MV1). Missing: not on the
// share. NeedsConversion: on the share, but in a form the viewer cannot show; shown as a placeholder.
public enum LegacyImageStatus
{
    NotChecked,
    OnShare,
    Moved,
    Missing,
    NeedsConversion,
}

// The key of an image on the old PHP share: "{floor(id/1000)}/{id}" from the numeric legacy id only. The share's file is
// "{key}.data". A key that is not exactly that canonical shape (a sign, a leading zero, another separator, a wrong folder)
// is not a legacy image key.
public static class LegacyImageKeys
{
    public const string FileSuffix = ".data";
    private const int MaxDigits = 10;

    public static string KeyOf(int legacyId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(legacyId);
        return $"{DirectoryOf(legacyId)}/{legacyId.ToString(CultureInfo.InvariantCulture)}";
    }

    public static string DirectoryOf(int legacyId) => (legacyId / 1000).ToString(CultureInfo.InvariantCulture);

    public static bool TryParse(string? key, out int legacyId)
    {
        legacyId = 0;
        var parts = key?.Split('/');
        if (parts is not [var dir, var id] || !IsCanonicalNumber(dir, allowZero: true) || !IsCanonicalNumber(id, allowZero: false)
            || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || DirectoryOf(value) != dir)
        {
            return false;
        }

        legacyId = value;
        return true;
    }

    private static bool IsCanonicalNumber(string text, bool allowZero) =>
        text.Length is > 0 and <= MaxDigits
        && text.All(char.IsAsciiDigit)
        && (text[0] != '0' || (allowZero && text == "0"));
}
