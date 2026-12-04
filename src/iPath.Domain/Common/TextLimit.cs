namespace iPath.Domain.Common;

public static class TextLimit
{
    // At most maxLength UTF-16 units, never ending in half a surrogate pair (Normalize throws on one, and Postgres
    // cannot store it).
    public static string Cut(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var length = maxLength > 0 && char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..length];
    }

    // At most maxLength UTF-16 units, cut between text elements: never inside a surrogate pair or a combining sequence.
    public static string CutAtTextElement(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var end = 0;
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(value);
        while (elements.MoveNext() && elements.ElementIndex + ((string)elements.Current).Length <= maxLength)
        {
            end = elements.ElementIndex + ((string)elements.Current).Length;
        }

        return value[..end];
    }
}
