using System.Text;
using iPath.Application.EmailImport;
using MimeKit;

namespace iPath.Infrastructure.EmailImport;

// A parsed mail as the importer sees it. The text is plain: an HTML part is reduced to text (tags, scripts and styles dropped; nothing is fetched from the
// net, an image is never loaded). Attachments are read on demand.
public static class IncomingMessageFactory
{
    public static IncomingMessage From(MimeMessage message)
    {
        var from = message.From.Mailboxes.FirstOrDefault()?.Address;
        return new IncomingMessage(
            string.IsNullOrWhiteSpace(from) ? null : from.Trim().ToLowerInvariant(),
            message.Subject ?? string.Empty,
            TextOf(message),
            [.. message.Headers.Select(h => new MessageHeader(h.Field, h.Value))],
            DeliveryReportOf(message),
            [.. AttachmentsOf(message)]);
    }

    internal static string TextOf(MimeMessage message)
    {
        var plain = message.TextBody;
        if (!string.IsNullOrWhiteSpace(plain))
        {
            return plain.Trim();
        }

        var html = message.HtmlBody;
        return string.IsNullOrWhiteSpace(html) ? string.Empty : HtmlText.From(html);
    }

    private static string? DeliveryReportOf(MimeMessage message)
    {
        if (message.Body is not MultipartReport { ReportType: { } type } report || !type.Equals("delivery-status", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var status in report.OfType<MessageDeliveryStatus>())
        {
            foreach (var group in status.StatusGroups)
            {
                foreach (var header in group)
                {
                    text.Append(header.Field).Append(": ").Append(header.Value).Append('\n');
                }

                text.Append('\n');
            }
        }

        return text.ToString();
    }

    private static IEnumerable<IncomingAttachment> AttachmentsOf(MimeMessage message)
    {
        foreach (var part in message.BodyParts)
        {
            if (part is MessagePart { Message: { } inner } && part.IsAttachment)
            {
                yield return new IncomingAttachment(part.ContentDisposition?.FileName ?? part.ContentType.Name, "message/rfc822", null, _ =>
                {
                    var stream = new MemoryStream();
                    inner.WriteTo(stream);
                    stream.Position = 0;
                    return Task.FromResult<Stream>(stream);
                });
                continue;
            }

            if (part is not MimePart { Content: { } content } file)
            {
                continue;
            }

            var name = file.FileName;
            var isTextBody = file.ContentType.IsMimeType("text", "plain") || file.ContentType.IsMimeType("text", "html");

            // An attachment, or a named part that is not the text of the message (some mailers send a picture "inline" with a file name).
            if (!file.IsAttachment && (name is null || isTextBody))
            {
                continue;
            }

            long? hint = null;
            try
            {
                hint = content.Stream?.Length;
            }
            catch (NotSupportedException)
            {
                // No length known: the decoded size is checked while it is read.
            }

            yield return new IncomingAttachment(name, file.ContentType.MimeType, hint, _ =>
            {
                var stream = new MemoryStream();
                content.DecodeTo(stream);
                stream.Position = 0;
                return Task.FromResult<Stream>(stream);
            });
        }
    }
}
