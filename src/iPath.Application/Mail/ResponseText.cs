using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using iPath.Domain.Questionnaires;

namespace iPath.Application.Mail;

// NOTIF4: the readable text of a case's form, built on the server for the new-case mail. It is the same algorithm as the case page's (ui/src/questionnaires/responseToText.ts,
// formText.ts and sanitizeResponse.ts), written again in C# so that a mail says exactly what the page says for the same case and language: Template (the template of the
// form's own language, see TemplateFor, else the answer list), Summary (one line per section) and the answer list, empty and "unanswered" answers left out. test/fixtures/case-text/parity.json holds
// inputs and the outputs of the TypeScript version; ResponseTextParityTests (C#) and responseTextParity.test.ts (TypeScript) both read it, so a change on one side only fails a test.
// The stored response is untrusted: it is read field by field (Sanitize) like the page does, and only plain text comes out. Never HTML.
public sealed record TextWords(string Yes, string No, string Attachment)
{
    public static TextWords For(string language) => language switch
    {
        "de" => new("ja", "nein", "Anhang"),
        "fr" => new("oui", "non", "pièce jointe"),
        _ => new("yes", "no", "attachment"),
    };

    // WIZTXT1: the form's own language decides the small words when iPath has them; otherwise the reader's words stay.
    public static TextWords ForForm(string? formLanguage, TextWords readerWords)
    {
        if (string.IsNullOrWhiteSpace(formLanguage))
        {
            return readerWords;
        }

        var primary = formLanguage.Trim().Split('-', '_')[0].ToLowerInvariant();
        return primary switch
        {
            "en" => new("yes", "no", "attachment"),
            "de" => new("ja", "nein", "Anhang"),
            "fr" => new("oui", "non", "pièce jointe"),
            _ => readerWords,
        };
    }
}

public sealed record AnswerRow(string Question, string Answer);

public sealed record AnswerGroup(string? Group, List<AnswerRow> Rows);

public sealed record FormTextResult(string Text, QuestionnaireTextMode Mode, IReadOnlyList<AnswerGroup> Groups, int Count);

public static partial class ResponseText
{
    public const int SummaryTextLimit = 120;

    public const int SummaryLineLimit = 600;

    private const int MaxDepth = 24;
    private const int MaxNodes = 20_000;
    private const int MaxText = 20_000;
    private const int MaxLinkId = 256;

    private static readonly TextWords EnglishWords = new("yes", "no", "attachment");

    // The page's formText(): the form (parsed), the response (sanitised), the template (of the FORM's language, see TemplateFor), the grouped answers and the readable text.
    public static FormTextResult FormText(string questionnaireJson, string responseJson, QuestionnaireTextMode wanted, IReadOnlyList<QuestionnaireTextTemplate> templates, string language, TextWords words)
    {
        var (form, formLanguage) = ParseForm(questionnaireJson);
        var items = ParseResponse(responseJson);
        words = TextWords.ForForm(formLanguage, words);
        var template = TemplateFor(templates, language, formLanguage);
        var groups = AnswerGroups(form, items, words);
        var (mode, text) = ReadableText(form, items, wanted, template, words);
        return new FormTextResult(text, mode, groups, groups.Sum(g => g.Rows.Count));
    }

    // TPLLANG1: the template follows the FORM's language, not the reader's (form content is never translated). The page's templateFor(); first hit wins, a template counts only
    // when its text is not blank: 1. the template of the form's own language (primary subtag, case-insensitive: "de-CH" = "de"); 2. the form has a language but none matches: the only
    // template, if exactly one; 3. the form has no language: the template of the reader's language, else the only template, if exactly one; 4. none (the answer list or the summary).
    public static string? TemplateFor(IReadOnlyList<QuestionnaireTextTemplate> templates, string readerLanguage, string? formLanguage)
    {
        var usable = templates.Where(t => Trim(t.Text).Length > 0).ToList();
        var own = formLanguage is null ? string.Empty : PrimaryLanguage(formLanguage);
        if (own.Length > 0)
        {
            var match = usable.FirstOrDefault(t => PrimaryLanguage(t.Language) == own);
            return match is not null ? match.Text : usable.Count == 1 ? usable[0].Text : null;
        }

        var read = usable.FirstOrDefault(t => t.Language == readerLanguage);
        return read is not null ? read.Text : usable.Count == 1 ? usable[0].Text : null;
    }

    // "de-CH" and "DE" give "de"; a blank tag gives "".
    private static string PrimaryLanguage(string tag) => tag.Trim().Split('-', '_')[0].ToLowerInvariant();

    // ---- the readable text --------------------------------------------------------------------------------------------------------

    private static (QuestionnaireTextMode Mode, string Text) ReadableText(List<QItem> form, List<RItem> items, QuestionnaireTextMode wanted, string? template, TextWords words)
    {
        if (wanted == QuestionnaireTextMode.Template && template is not null && Trim(template).Length > 0)
        {
            return (QuestionnaireTextMode.Template, FromTemplate(template, items, words));
        }

        var texts = Texts(form);
        if (wanted == QuestionnaireTextMode.Summary)
        {
            return (QuestionnaireTextMode.Summary, string.Join('\n', SummaryLines(items, texts, words)));
        }

        return (QuestionnaireTextMode.AnswerList, string.Join('\n', AnswerList(items, texts, words, [])));
    }

    // ---- model of the questionnaire and the response ------------------------------------------------------------------------------

    private sealed record QItem(string LinkId, string? Text, List<QItem> Children);

    private sealed class RCoding
    {
        public string? Code { get; init; }

        public string? Display { get; init; }
    }

    private sealed class RQuantity
    {
        public double? Value { get; init; }

        public string? Unit { get; init; }

        public string? Code { get; init; }
    }

    private sealed class RAnswer
    {
        public string? ValueString { get; set; }

        public string? ValueDate { get; set; }

        public string? ValueDateTime { get; set; }

        public string? ValueTime { get; set; }

        public bool? ValueBoolean { get; set; }

        public double? ValueInteger { get; set; }

        public double? ValueDecimal { get; set; }

        public string? ValueUri { get; set; }

        public RCoding? ValueCoding { get; set; }

        public RQuantity? ValueQuantity { get; set; }

        public bool HasAttachment { get; set; }

        public string? AttachmentTitle { get; set; }

        public string? ReferenceDisplay { get; set; }

        public bool HasReference { get; set; }

        public List<RItem> Item { get; set; } = [];
    }

    private sealed class RItem
    {
        public required string LinkId { get; init; }

        public string? Text { get; set; }

        public List<RAnswer> Answer { get; set; } = [];

        public List<RItem> Item { get; set; } = [];
    }

    // ---- reading the questionnaire (trusted: written by the community's admins, but read defensively) -----------------------------------

    // The items, and the questionnaire's own language (Questionnaire.language; null when missing, not a string or blank).
    private static (List<QItem> Items, string? Language) ParseForm(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ([], null);
            }

            var language = Str(root, "language") is { } tag && PrimaryLanguage(tag).Length > 0 ? tag.Trim() : null;
            return (root.TryGetProperty("item", out var items) && items.ValueKind == JsonValueKind.Array ? QItems(items, 0) : [], language);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return ([], null);
        }
    }

    private static List<QItem> QItems(JsonElement array, int depth)
    {
        var result = new List<QItem>();
        if (array.ValueKind != JsonValueKind.Array || depth > 64)
        {
            return result;
        }

        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            result.Add(new QItem(Str(entry, "linkId") ?? string.Empty, Str(entry, "text"), entry.TryGetProperty("item", out var nested) ? QItems(nested, depth + 1) : []));
        }

        return result;
    }

    // The page's Map(allItems(...).map(i => [linkId, text])): depth first, a later item with the same linkId wins.
    private static Dictionary<string, string?> Texts(List<QItem> form)
    {
        var map = new Dictionary<string, string?>();
        void Walk(List<QItem> items)
        {
            foreach (var item in items)
            {
                map[item.LinkId] = item.Text;
                Walk(item.Children);
            }
        }

        Walk(form);
        return map;
    }

    // ---- sanitising the response (sanitizeResponse.ts, field by field, nothing copied by key) ------------------------------------------

    private sealed class Budget
    {
        public int Nodes = MaxNodes;
    }

    private static List<RItem> ParseResponse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("item", out var items) ? Items(items, 0, new Budget()) : [];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    // A string with a lone surrogate escape (a crafted or buggy client can store one; the page reads it) cannot be read as text: the field is skipped, as one that is too long.
    private static string? Str(JsonElement source, string name, int limit = MaxText)
    {
        if (!source.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString() is { } text && text.Length <= limit ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool TryObject(JsonElement source, string name, out JsonElement value) =>
        source.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

    private static RCoding? Coding(JsonElement source, string name)
    {
        if (!TryObject(source, name, out var value))
        {
            return null;
        }

        var system = Str(value, "system", 500);
        var code = Str(value, "code", 500);
        var display = Str(value, "display", 1000);
        return system is null && code is null && display is null ? null : new RCoding { Code = code, Display = display };
    }

    private static RQuantity? Quantity(JsonElement source, string name)
    {
        if (!TryObject(source, name, out var value))
        {
            return null;
        }

        double? number = value.TryGetProperty("value", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
        var unit = Str(value, "unit", 200);
        var code = Str(value, "code", 200);
        return number is null && unit is null && code is null ? null : new RQuantity { Value = number, Unit = unit, Code = code };
    }

    private static bool IsWeb(string text) => text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static RAnswer? Answer(JsonElement source, int depth, Budget budget)
    {
        if (source.ValueKind != JsonValueKind.Object || budget.Nodes-- <= 0)
        {
            return null;
        }

        var result = new RAnswer { ValueString = Str(source, "valueString"), ValueDate = Str(source, "valueDate", 64), ValueDateTime = Str(source, "valueDateTime", 64), ValueTime = Str(source, "valueTime", 64) };
        if (source.TryGetProperty("valueBoolean", out var boolean) && boolean.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            result.ValueBoolean = boolean.GetBoolean();
        }

        if (source.TryGetProperty("valueInteger", out var integer) && integer.ValueKind == JsonValueKind.Number && integer.TryGetDouble(out var whole) && double.IsFinite(whole) && Math.Floor(whole) == whole)
        {
            result.ValueInteger = whole;
        }

        if (source.TryGetProperty("valueDecimal", out var decimalValue) && decimalValue.ValueKind == JsonValueKind.Number && decimalValue.TryGetDouble(out var fraction) && double.IsFinite(fraction))
        {
            result.ValueDecimal = fraction;
        }

        var uri = Str(source, "valueUri", 2000);
        if (uri is not null && IsWeb(uri))
        {
            result.ValueUri = uri;
        }

        result.ValueCoding = Coding(source, "valueCoding");
        result.ValueQuantity = Quantity(source, "valueQuantity");
        if (TryObject(source, "valueAttachment", out var attachment))
        {
            var title = Str(attachment, "title", 500);
            var url = Str(attachment, "url", 2000);
            var keepUrl = url is not null && IsWeb(url);
            if (title is not null || keepUrl)
            {
                result.HasAttachment = true;
                result.AttachmentTitle = title;
            }
        }

        if (TryObject(source, "valueReference", out var reference) && Str(reference, "display", 1000) is { } display)
        {
            result.HasReference = true;
            result.ReferenceDisplay = display;
        }

        if (source.TryGetProperty("item", out var nested))
        {
            result.Item = Items(nested, depth + 1, budget);
        }

        return result;
    }

    private static List<RItem> Items(JsonElement array, int depth, Budget budget)
    {
        var result = new List<RItem>();
        if (array.ValueKind != JsonValueKind.Array || depth > MaxDepth)
        {
            return result;
        }

        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var linkId = Str(entry, "linkId", MaxLinkId);
            if (string.IsNullOrEmpty(linkId) || budget.Nodes-- <= 0)
            {
                continue;
            }

            var item = new RItem { LinkId = linkId, Text = Str(entry, "text", 2000) };
            if (entry.TryGetProperty("answer", out var answers) && answers.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in answers.EnumerateArray())
                {
                    if (Answer(a, depth + 1, budget) is { } answer)
                    {
                        item.Answer.Add(answer);
                    }
                }
            }

            if (entry.TryGetProperty("item", out var nested))
            {
                item.Item = Items(nested, depth + 1, budget);
            }

            result.Add(item);
        }

        return result;
    }

    // ---- JavaScript string rules the text depends on -------------------------------------------------------------------------------------

    // JavaScript's white space (\s, trim): the Unicode space separators, the line terminators and the byte order mark.
    private static bool IsSpace(char c) =>
        c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00A0' or '\u1680' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF'
        || (c >= '\u2000' && c <= '\u200A');

    private static string Trim(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsSpace(text[start]))
        {
            start++;
        }

        while (end > start && IsSpace(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    private static string TrimEnd(string text)
    {
        var end = text.Length;
        while (end > 0 && IsSpace(text[end - 1]))
        {
            end--;
        }

        return text[..end];
    }

    // text.replace(/\s+/g, ' ').trim()
    private static string OneLine(string text)
    {
        var builder = new StringBuilder(text.Length);
        var inSpace = false;
        foreach (var c in text)
        {
            if (IsSpace(c))
            {
                if (!inSpace)
                {
                    builder.Append(' ');
                }

                inSpace = true;
            }
            else
            {
                builder.Append(c);
                inSpace = false;
            }
        }

        return Trim(builder.ToString());
    }

    private static string Clean(string? text) => OneLine(text ?? string.Empty).Normalize(NormalizationForm.FormC);

    private static string JsNumber(double value)
    {
        if (value == Math.Floor(value) && Math.Abs(value) < 1e21)
        {
            return value == 0 ? "0" : value.ToString("0", CultureInfo.InvariantCulture);
        }

        var text = value.ToString("R", CultureInfo.InvariantCulture);
        var e = text.IndexOf('E');
        if (e < 0)
        {
            return text;
        }

        var exponent = int.Parse(text[(e + 1)..], CultureInfo.InvariantCulture);
        return $"{text[..e]}e{(exponent < 0 ? "-" : "+")}{Math.Abs(exponent)}";
    }

    // Cut at a word boundary with an ellipsis; a text without a usable space is cut hard. By code points, so no lone surrogate is left.
    private static string CutText(string text, int limit = SummaryTextLimit)
    {
        var runes = text.EnumerateRunes().ToList();
        if (runes.Count <= limit)
        {
            return text;
        }

        var head = runes.Take(limit).ToList();
        var space = head.FindLastIndex(r => r.Value == ' ');
        var kept = space >= limit / 2.0 ? head.Take(space) : head;
        var cut = string.Concat(kept.Select(r => r.ToString()));
        return TrailingPunctuation().Replace(cut, string.Empty) + "…";
    }

    [GeneratedRegex(@"[\s,;:.\-–]+\z")]
    private static partial Regex TrailingPunctuation();

    [GeneratedRegex(@"\{([^{}\s]+)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("\uE000(\\d+)\uE001")]
    private static partial Regex ValueMarkPattern();

    // ---- values -------------------------------------------------------------------------------------------------------------------------

    private static string ValueOf(RAnswer answer, TextWords words, int? limit = null)
    {
        string Cut(string text) => limit is { } l ? CutText(text, l) : text;
        if (answer.ValueCoding is { } coding)
        {
            return Cut(Clean(!string.IsNullOrEmpty(coding.Display) ? coding.Display : coding.Code));
        }

        if (answer.ValueQuantity is { } quantity)
        {
            // A quantity without a number (only a unit) is not an answer.
            return quantity.Value is { } number ? Cut(Clean($"{JsNumber(number)} {(!string.IsNullOrEmpty(quantity.Unit) ? quantity.Unit : quantity.Code ?? string.Empty)}")) : string.Empty;
        }

        if (answer.ValueBoolean is { } boolean)
        {
            return boolean ? words.Yes : words.No;
        }

        // An attachment without a title is still an answer.
        if (answer.HasAttachment)
        {
            var title = Clean(answer.AttachmentTitle);
            return Cut(title.Length > 0 ? title : !string.IsNullOrEmpty(words.Attachment) ? words.Attachment : "attachment");
        }

        if (answer.HasReference)
        {
            return Cut(Clean(answer.ReferenceDisplay));
        }

        var plain = answer.ValueString
            ?? (answer.ValueInteger is { } integer ? JsNumber(integer) : null)
            ?? (answer.ValueDecimal is { } fraction ? JsNumber(fraction) : null)
            ?? answer.ValueDate ?? answer.ValueDateTime ?? answer.ValueTime ?? answer.ValueUri;
        return plain is null ? string.Empty : Cut(OneLine(plain));
    }

    private static string LabelOf(RItem item, Dictionary<string, string?> texts, int? limit = null)
    {
        var raw = !string.IsNullOrEmpty(item.Text) ? item.Text : texts.GetValueOrDefault(item.LinkId) is { Length: > 0 } own ? own : item.LinkId;
        var label = OneLine(raw);
        return limit is { } l ? CutText(label, l) : label;
    }

    // "Answered": a value that is not empty and not the form's explicit "unanswered" option.
    private static bool IsUnanswered(RAnswer answer) => ValueOf(answer, EnglishWords).Length == 0 || IsUnansweredOption(answer);

    private static List<RAnswer> Answered(RItem item) => item.Answer.Where(a => !IsUnanswered(a)).ToList();

    // The items below an item: its own and the ones under its answers (follow-up questions).
    private static List<RItem> Children(RItem item) => [.. item.Item, .. item.Answer.SelectMany(a => a.Item)];

    // ---- yes / no / unknown / unanswered (the same code and word lists as responseToText.ts) ----------------------------------------------

    private static readonly HashSet<string> UnansweredCodes = ["no-information-provided", "no-data", "not-answered"];
    private static readonly HashSet<string> UnknownCodes = ["unknown", "unk", "asku", "asked-unknown"];
    private static readonly HashSet<string> YesCodes = ["373066001"];
    private static readonly HashSet<string> NoCodes = ["373067005"];

    private static readonly Regex UnansweredDisplays = new(@"^(no information( provided)?|no data|not answered|keine angaben?|keine daten|nicht beantwortet|aucune information|pas d.information|pas de donn[ée]es|non renseign[ée]e?)\.?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UnknownDisplays = new(@"^(unknown|not known|unklar|unbekannt|inconnue?|sconosciuto|non noto)\.?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex YesDisplays = new(@"^(yes|ja|oui|sì)\.?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NoDisplays = new(@"^(no|nein|non)\.?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string? CodeOf(RAnswer answer) => Clean(answer.ValueCoding?.Code).ToLowerInvariant() is { Length: > 0 } code ? code : null;

    private static bool IsUnansweredOption(RAnswer answer)
    {
        var code = CodeOf(answer);
        var display = Clean(answer.ValueCoding?.Display);
        return (code is not null && UnansweredCodes.Contains(code)) || (display.Length > 0 && UnansweredDisplays.IsMatch(display));
    }

    private static bool IsUnknownAnswer(RAnswer answer)
    {
        var code = CodeOf(answer);
        var display = Clean(answer.ValueCoding?.Display);
        return (code is not null && UnknownCodes.Contains(code)) || (display.Length > 0 && UnknownDisplays.IsMatch(display));
    }

    private static bool? CodedYesNo(RAnswer answer)
    {
        if (answer.ValueCoding is null)
        {
            return null;
        }

        var code = CodeOf(answer);
        var display = Clean(answer.ValueCoding.Display);
        if ((code is not null && YesCodes.Contains(code)) || (display.Length > 0 && YesDisplays.IsMatch(display)))
        {
            return true;
        }

        if ((code is not null && NoCodes.Contains(code)) || (display.Length > 0 && NoDisplays.IsMatch(display)))
        {
            return false;
        }

        return null;
    }

    // The yes / no of each answer of ONE question (aligned with the answers): valueBoolean, or a coded yes / no when every answer of the question is one (or "unknown").
    private static List<bool?> Truths(List<RAnswer> answers)
    {
        var allYesNo = answers.All(a => a.ValueBoolean is not null || (a.ValueCoding is not null && (CodedYesNo(a) is not null || IsUnknownAnswer(a))));
        return answers.Select(a => a.ValueBoolean is { } b ? b : allYesNo ? CodedYesNo(a) : null).ToList();
    }

    // ---- the Summary ----------------------------------------------------------------------------------------------------------------------

    // THE RULE (3 Dec 2026): the Summary leaves out only what was not answered, and nothing else (an explicit "no" shows).
    private static List<RAnswer> Shown(RItem item) => item.Answer.Where(a => !IsUnanswered(a)).ToList();

    private static bool IsGroup(RItem item) => Shown(item).Count == 0 && Children(item).Count > 0;

    private static bool IsQuantity(RItem item) => Shown(item).Any(a => a.ValueQuantity is not null);

    private static List<string> Pieces(RItem item, Dictionary<string, string?> texts, TextWords words, bool nested, bool bare)
    {
        var answers = Shown(item);
        if (answers.Count == 0)
        {
            return ListPieces(Children(item), texts, words, nested);
        }

        var label = LabelOf(item, texts, SummaryTextLimit);
        var sub = ListPieces(Children(item), texts, words, true);
        var attached = sub.Count == 0;
        string WithSub(string text)
        {
            if (attached)
            {
                return text;
            }

            attached = true;
            return $"{text} ({string.Join(", ", sub)})";
        }

        var output = new List<string>();
        var truth = Truths(answers);
        var booleans = truth.Where(t => t is not null).ToHashSet();
        if (booleans.Contains(true))
        {
            output.Add(WithSub(label));
        }

        if (booleans.Contains(false))
        {
            // An explicit "no" whose follow-ups are answered shows them too: "Pain (no, Night pain)".
            output.Add(attached ? $"{label} ({words.No})" : $"{label} ({words.No}, {string.Join(", ", sub)})");
            attached = true;
        }

        var quantities = answers.Where(a => a.ValueQuantity is not null).Select(a => ValueOf(a, words, SummaryTextLimit)).Distinct().ToList();
        if (quantities.Count > 0)
        {
            output.Add(WithSub(bare ? string.Join(", ", quantities) : $"{label} {string.Join(", ", quantities)}"));
        }

        var others = answers
            .Where((a, i) => truth[i] is null && a.ValueQuantity is null)
            .Select(a => a.ValueCoding is not null && !nested && !IsUnknownAnswer(a) ? ValueOf(a, words, SummaryTextLimit) : $"{label}: {ValueOf(a, words, SummaryTextLimit)}")
            .Distinct();
        output.AddRange(others);

        // Follow-ups of an answer that has no bracket to hold them (free text, coded) stand next to it, each with its question.
        if (!attached)
        {
            output.AddRange(sub);
        }

        return output;
    }

    // Several items next to each other: a single quantity among them is bare when they are follow-ups.
    private static List<string> ListPieces(List<RItem> items, Dictionary<string, string?> texts, TextWords words, bool nested)
    {
        var single = nested && items.Count(IsQuantity) == 1;
        return items.SelectMany(item => Pieces(item, texts, words, nested, single && IsQuantity(item))).ToList();
    }

    // Top-level items outside any group collect into one unlabelled line at their place.
    private static List<string> SummaryLines(List<RItem> items, Dictionary<string, string?> texts, TextWords words)
    {
        var lines = new List<string>();
        var loose = new List<RItem>();
        void Add(string head, List<string> own)
        {
            if (own.Count > 0)
            {
                lines.Add(CutText($"{head}{string.Join(", ", own)}", SummaryLineLimit));
            }
        }

        void Flush()
        {
            Add(string.Empty, ListPieces(loose, texts, words, false));
            loose = [];
        }

        foreach (var item in items)
        {
            if (!IsGroup(item))
            {
                loose.Add(item);
                continue;
            }

            Flush();
            Add($"{LabelOf(item, texts, SummaryTextLimit)}: ", ListPieces(Children(item), texts, words, false));
        }

        Flush();
        return lines;
    }

    // ---- the answer list and the grouped list ---------------------------------------------------------------------------------------------

    private static List<string> AnswerList(List<RItem> items, Dictionary<string, string?> texts, TextWords words, List<string> output)
    {
        foreach (var item in items)
        {
            var values = Answered(item).Select(a => ValueOf(a, words)).ToList();
            if (values.Count > 0)
            {
                output.Add($"{LabelOf(item, texts)}: {string.Join(", ", values)}");
            }

            AnswerList(Children(item), texts, words, output);
        }

        return output;
    }

    // The grouped list: a group of the form is a header with its answered items below; answered items outside any group collect under no header.
    private static List<AnswerGroup> AnswerGroups(List<QItem> form, List<RItem> items, TextWords words)
    {
        var texts = Texts(form);
        List<AnswerRow> RowsOf(RItem item)
        {
            var values = Answered(item).Select(a => ValueOf(a, words)).ToList();
            var own = values.Count > 0 ? new List<AnswerRow> { new(LabelOf(item, texts), string.Join(", ", values)) } : [];
            return [.. own, .. Children(item).SelectMany(RowsOf)];
        }

        var groups = new List<AnswerGroup>();
        foreach (var item in items)
        {
            var rows = RowsOf(item);
            if (rows.Count == 0)
            {
                continue;
            }

            var isGroup = Answered(item).Count == 0 && Children(item).Count > 0;
            var group = isGroup ? LabelOf(item, texts) : null;
            if (group is null && groups.Count > 0 && groups[^1].Group is null)
            {
                groups[^1].Rows.AddRange(rows);
            }
            else
            {
                groups.Add(new AnswerGroup(group, rows));
            }
        }

        return groups;
    }

    // ---- the template ---------------------------------------------------------------------------------------------------------------------

    private static List<RItem> FindAll(List<RItem> items, string linkId, List<RItem> output)
    {
        foreach (var item in items)
        {
            if (item.LinkId == linkId)
            {
                output.Add(item);
            }
            else
            {
                FindAll(Children(item), linkId, output);
            }
        }

        return output;
    }

    // inner: a follow-up under an answer shows its value only ("Pain (3 weeks)").
    private static string Short(RItem item, TextWords words, bool inner = false)
    {
        var values = Answered(item);
        var sub = string.Join(", ", Children(item).Select(k => Short(k, words, values.Count > 0)).Where(s => s.Length > 0));
        if (values.Count == 0)
        {
            return sub;
        }

        var truth = Truths(values);
        if (values.Count == 1 && truth[0] == false)
        {
            return string.Empty;
        }

        var label = OneLine(!string.IsNullOrEmpty(item.Text) ? item.Text : item.LinkId);
        var joined = string.Join(", ", values.Select(a => ValueOf(a, words)));
        var head = values.Count == 1 && truth[0] == true ? label : inner ? joined : $"{label} {joined}";
        return head + (sub.Length > 0 ? $" ({sub})" : string.Empty);
    }

    private static string Fill(List<RItem> items, string linkId, TextWords words) =>
        string.Join("; ", FindAll(items, linkId, []).Select(item =>
        {
            var values = Answered(item);
            var truth = Truths(values);
            // A coded yes / no reads like a boolean here too (the word of the reader's language).
            string Text(RAnswer a, int i) => truth[i] is null ? ValueOf(a, words) : truth[i] == true ? words.Yes : words.No;
            return values.Count > 0
                ? string.Join(", ", values.Select(Text))
                : string.Join(", ", Children(item).Select(k => Short(k, words)).Where(s => s.Length > 0));
        }).Where(s => s.Length > 0));

    // TPLLANG1 addendum: text between two placeholders that is only spaces and ", ; : ·" is a separator. An empty placeholder takes its separator with it: the one on its left,
    // and, while no placeholder before it on the line has a value, the one on its right. A label ("Symptoms: {x}") is not a separator. The page's templateLine() is the same code.
    private static bool SeparatorOnly(string text) => text.All(c => c is ' ' or '\t' or ',' or ';' or ':' or '·');

    // TPLMD1: one template line with its placeholders filled. The values are not put in as text but as marks (ValueMark) with their texts in `values`, so that the Markdown of
    // the template is read before any answer is in it (an answer never formats). Null: the line is dropped. The page's templateLine() is the same code.
    private static string? TemplateLine(string line, List<RItem> items, TextWords words, List<string> values)
    {
        var found = Placeholder().Matches(line);
        if (found.Count == 0)
        {
            return TrimEnd(StripMarks(line));
        }

        var filled = found.Select(m => Fill(items, m.Groups[1].Value, words)).ToList();
        if (filled.All(v => v.Length == 0))
        {
            return null;
        }

        var literals = new List<string>();
        var at = 0;
        foreach (Match m in found)
        {
            literals.Add(StripMarks(line[at..m.Index]));
            at = m.Index + m.Length;
        }

        literals.Add(StripMarks(line[at..]));
        var dropped = new HashSet<int>();
        var filledBefore = false;
        for (var k = 0; k < filled.Count; k++)
        {
            if (filled[k].Length > 0)
            {
                filledBefore = true;
                continue;
            }

            if (k > 0 && SeparatorOnly(literals[k]))
            {
                dropped.Add(k);
            }

            if (!filledBefore && k < filled.Count - 1 && SeparatorOnly(literals[k + 1]))
            {
                dropped.Add(k + 1);
            }
        }

        string Mark(int k)
        {
            if (filled[k].Length == 0)
            {
                return string.Empty;
            }

            values.Add(filled[k]);
            return $"{ValueOpen}{values.Count - 1}{ValueClose}";
        }

        var text = new StringBuilder(literals[0]).Append(Mark(0));
        for (var k = 1; k < filled.Count; k++)
        {
            text.Append(dropped.Contains(k) ? string.Empty : literals[k]).Append(Mark(k));
        }

        return TrimEnd(text.Append(literals[filled.Count]).ToString());
    }

    // ---- TPLMD1: the small Markdown of a template, as plain text -----------------------------------------------------------------------------
    // The page (templateMarkdown.ts) draws **bold**, *italic*, # / ## / ### headers and "- " / "* " bullets; the plain text here (mail, titles, AI) has the marks removed:
    // "**x**" and "*x*" give "x", "# Title" gives "Title", a bullet gives "- item". Values are never touched. Everything else stays as written.
    private const char ValueOpen = '\uE000';
    private const char ValueClose = '\uE001';
    private const int MaxMarkDepth = 3;

    private static string StripMarks(string text) => text.Replace(ValueOpen.ToString(), string.Empty).Replace(ValueClose.ToString(), string.Empty);

    // The line without its block mark ("# ", "- "), and whether it is a bullet. A mark starts in column 0 and needs a space or tab and then text (a character that is not
    // white space); the page's classifyLine() has the same rule, a line separator in the rest makes it plain text there (a regexp's "." does not match one).
    private static (bool Marked, bool Bullet, string Content) ClassifyLine(string line)
    {
        var markLength = 0;
        var bullet = false;
        if (line.Length > 0 && line[0] == '#')
        {
            while (markLength < 3 && markLength < line.Length && line[markLength] == '#')
            {
                markLength++;
            }
        }
        else if (line.Length > 0 && line[0] is '-' or '*')
        {
            markLength = 1;
            bullet = true;
        }

        if (markLength == 0 || markLength >= line.Length || line[markLength] is not (' ' or '\t'))
        {
            return (false, false, line);
        }

        var start = markLength;
        while (start < line.Length && line[start] is ' ' or '\t')
        {
            start++;
        }

        var rest = line[start..];
        return rest.Length == 0 || IsSpace(rest[0]) || rest.Contains('\u2028') || rest.Contains('\u2029') ? (false, false, line) : (true, bullet, rest);
    }

    // The end of an emphasis opened before `from`: a run of stars with a non-space before it, two or more for "**", exactly one for "*"; -1 when none.
    private static int CloseOf(string text, bool strong, int from)
    {
        for (var k = from + 1; k < text.Length; k++)
        {
            if (text[k] != '*')
            {
                continue;
            }

            var run = 1;
            while (k + run < text.Length && text[k + run] == '*')
            {
                run++;
            }

            if (!IsSpace(text[k - 1]) && (strong ? run >= 2 : run == 1))
            {
                return k;
            }

            k += run - 1;
        }

        return -1;
    }

    // The text without its emphasis marks (parseInline + flatten of the page). An opening mark needs a non-space after it and a closing one; otherwise it stays.
    private static string WithoutEmphasis(string text, int depth = 0)
    {
        var result = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '*' && depth < MaxMarkDepth)
            {
                var strong = i + 1 < text.Length && text[i + 1] == '*';
                var length = strong ? 2 : 1;
                var start = i + length;
                if (start < text.Length && !IsSpace(text[start]))
                {
                    var end = CloseOf(text, strong, start);
                    if (end > start)
                    {
                        result.Append(WithoutEmphasis(text[start..end], depth + 1));
                        i = end + length;
                        continue;
                    }
                }
            }

            result.Append(text[i]);
            i++;
        }

        return result.ToString();
    }

    private static string PlainLine(string text, List<string> values) =>
        ValueMarkPattern().Replace(WithoutEmphasis(text), m => values[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)]);

    private static string FromTemplate(string template, List<RItem> items, TextWords words)
    {
        var lines = new List<string>();
        foreach (var raw in template.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var (marked, bullet, content) = ClassifyLine(raw);
            var values = new List<string>();
            if (TemplateLine(content, items, words, values) is not { } text)
            {
                continue;
            }

            // A blank line of the template stays a paragraph break, but never two in a row and never at the start.
            if (text.Length == 0 && !marked)
            {
                if (lines.Count > 0 && lines[^1].Length > 0)
                {
                    lines.Add(string.Empty);
                }

                continue;
            }

            var plain = PlainLine(text, values);
            lines.Add(bullet ? $"- {plain}" : plain);
        }

        return Trim(string.Join('\n', lines));
    }
}
