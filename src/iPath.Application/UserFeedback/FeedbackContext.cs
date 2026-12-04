using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using iPath.Domain.Common;
using iPath.Domain.UserFeedback;

namespace iPath.Application.UserFeedback;

// The one allow-list of the feedback context (FB1 rules S5 to S7). The UI builds the same shape; whatever arrives is rebuilt here field by
// field, so an unknown field, a wrong type or an oversized value is dropped and never stored. The user id is the caller's, not the body's.
// Paths keep GUIDs and fixed words only, so no case text, title, comment text, search text or file name can pass through them.
public static partial class FeedbackContextBuilder
{
    private const int MaxCalls = 10;
    private const int MaxErrors = 10;
    private const int MaxMessage = 200;
    private const int MaxBrowser = 100;
    private const int MaxSegments = 12;
    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    public static Result<string, Error> Build(JsonElement? raw, Guid userId)
    {
        if (raw is not { } context || context.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return Write(null, userId, MaxCalls, MaxErrors);
        }

        if (context.ValueKind != JsonValueKind.Object)
        {
            return FeedbackErrors.ContextInvalid;
        }

        if (context.GetRawText().Length > Feedback.RawContextMaxLength)
        {
            return FeedbackErrors.ContextTooLarge;
        }

        return Fit(context, userId);
    }

    // Segments of a path: a GUID, a fixed lower-case word or a route parameter name (":caseId") stay; every other value becomes ":x".
    // The query string and the fragment are cut off first.
    public static string? CleanPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var end = path.AsSpan().IndexOfAny('?', '#');
        var segments = (end < 0 ? path : path[..end]).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var kept = segments.Take(MaxSegments).Select(s =>
            Guid.TryParseExact(s, "D", out var id) ? id.ToString("D") : Word().IsMatch(s) || Parameter().IsMatch(s) ? s : ":x");
        return "/" + string.Join('/', kept);
    }

    // The stored string must fit its column on every provider: drop the oldest calls and errors until it does.
    private static Result<string, Error> Fit(JsonElement context, Guid userId)
    {
        for (var keep = MaxCalls; keep >= 0; keep--)
        {
            var json = Write(context, userId, keep, keep);
            if (json.Length <= Feedback.ContextMaxLength)
            {
                return json;
            }
        }

        return FeedbackErrors.ContextTooLarge;
    }

    private static string Write(JsonElement? source, Guid userId, int maxCalls, int maxErrors)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            if (source is { } context)
            {
                WriteBrowserFields(json, context);
            }

            json.WriteString("userId", userId.ToString("D"));
            json.WriteStartArray("failedCalls");
            foreach (var call in Items(source, "failedCalls", maxCalls))
            {
                var method = Str(call, "method", 10)?.ToUpperInvariant();
                var path = CleanPath(Str(call, "path", 300));
                var status = Int(call, "status", 0, 599);
                if (method is null || !Methods.Contains(method) || path is null || status is null)
                {
                    continue;
                }

                json.WriteStartObject();
                json.WriteString("method", method);
                json.WriteString("path", path);
                json.WriteNumber("status", status.Value);
                Text(json, "time", Time(call));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("errors");
            foreach (var error in Items(source, "errors", maxErrors))
            {
                var message = Str(error, "message", MaxMessage * 2) is { } raw ? CleanMessage(raw) : null;
                if (message is null)
                {
                    continue;
                }

                json.WriteStartObject();
                json.WriteString("message", message);
                Text(json, "time", Time(error));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return new UTF8Encoding(false).GetString(buffer.ToArray());
    }

    // Rule (S2): an error message never carries a value. Every quoted span becomes "…" and anything after a quote left open goes, because
    // browsers and libraries quote their input ("Unexpected token 'M', "Melanoma l"... is not valid JSON"); the text before "?" only.
    private const string Mark = "";

    public static string? CleanMessage(string message)
    {
        var text = QuotedSpan().Replace(message.Split('?')[0], Mark);
        var open = text.IndexOfAny(['"', '\'', '`', '“', '”']);
        if (open >= 0)
        {
            text = text[..open];
        }

        text = Spaces().Replace(text.Replace(Mark, "\"…\""), " ").Trim();
        text = text.Length > MaxMessage ? text[..MaxMessage] : text;
        return text.Length == 0 ? null : text;
    }

    private static void WriteBrowserFields(Utf8JsonWriter json, JsonElement context)
    {
        if (Obj(context, "page") is { } page)
        {
            var route = CleanPath(Str(page, "route", 200));
            var path = CleanPath(Str(page, "path", 200));
            if (route is not null || path is not null)
            {
                json.WriteStartObject("page");
                Text(json, "route", route);
                Text(json, "path", path);
                json.WriteEndObject();
            }
        }

        Text(json, "version", Matching(Str(context, "version", 40), Version()));
        Text(json, "commit", Matching(Str(context, "commit", 40), Commit()));
        Text(json, "browser", Str(context, "browser", MaxBrowser));
        if (Obj(context, "window") is { } window && Int(window, "width", 0, 20_000) is { } width && Int(window, "height", 0, 20_000) is { } height)
        {
            json.WriteStartObject("window");
            json.WriteNumber("width", width);
            json.WriteNumber("height", height);
            json.WriteEndObject();
        }

        Text(json, "time", Time(context));
    }

    private static void Text(Utf8JsonWriter json, string name, string? value)
    {
        if (value is not null)
        {
            json.WriteString(name, value);
        }
    }

    private static JsonElement? Obj(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static IEnumerable<JsonElement> Items(JsonElement? parent, string name, int max) =>
        parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Take(max)
            : [];

    // Control and format characters out, cut to max; null when it is not a string, holds a NUL or is empty.
    private static string? Str(JsonElement parent, string name, int max)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var cleaned = DisplayText.Clean(value.GetString());
        if (string.IsNullOrEmpty(cleaned))
        {
            return null;
        }

        return cleaned.Length > max ? cleaned[..max] : cleaned;
    }

    private static string? Matching(string? value, Regex pattern) => value is not null && pattern.IsMatch(value) ? value : null;

    private static int? Int(JsonElement parent, string name, int min, int max) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max
            ? number
            : null;

    private static string? Time(JsonElement parent) =>
        Str(parent, "time", 40) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex("\"[^\"]*\"|'[^']*'|`[^`]*`|“[^”]*”")]
    private static partial Regex QuotedSpan();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")]
    private static partial Regex Word();

    [GeneratedRegex("^:[A-Za-z]{1,32}$")]
    private static partial Regex Parameter();

    [GeneratedRegex(@"^[0-9A-Za-z.+-]{1,40}$")]
    private static partial Regex Version();

    [GeneratedRegex("^[0-9a-f]{7,40}$")]
    private static partial Regex Commit();
}
