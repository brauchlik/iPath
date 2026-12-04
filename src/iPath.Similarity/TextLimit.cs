namespace iPath.Similarity;

public static class TextLimit
{
    public const int DefaultMaxChars = 8000;

    // Trimmed, then cut to at most maxChars without splitting a surrogate pair. Used by the index command before sending and by the
    // sidecar before embedding, so both hash the same text.
    public static string Clip(string text, int maxChars)
    {
        var trimmed = text.Trim();
        if (trimmed.Length <= maxChars)
        {
            return trimmed;
        }

        var end = char.IsHighSurrogate(trimmed[maxChars - 1]) ? maxChars - 1 : maxChars;
        return trimmed[..end];
    }
}
