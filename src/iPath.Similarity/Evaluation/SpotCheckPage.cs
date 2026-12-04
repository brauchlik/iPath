using System.Net;
using System.Text;
using iPath.Similarity.Source;
using iPath.Similarity.Storage;

namespace iPath.Similarity.Evaluation;

// A local page for the maintainer to judge neighbours by eye. It holds case text, so it is written only outside the repo and the Files
// root, readable by this user only, and never by the tests with anything but synthetic text.
public static class SpotCheckPage
{
    // Returns warnings (no case data in them) for the caller to print.
    public static async Task<IReadOnlyList<string>> WriteAsync(
        string file,
        string? filesRoot,
        ICaseSource source,
        IReadOnlyList<SpotCheckSample> samples,
        CancellationToken ct)
    {
        var path = Path.GetFullPath(file);
        DataFolderGuard.Check(Path.GetDirectoryName(path)!, filesRoot);
        if (DataFolderGuard.IsLink(path))
        {
            throw new InvalidOperationException("The spot-check file path is a link; it is not followed.");
        }

        var warnings = new List<string>();
        if (DataFolderGuard.CloudSyncWarning(path) is { } warning)
        {
            warnings.Add(warning);
        }


        var wanted = samples.SelectMany(s => s.NeighbourIds.Append(s.QueryId)).ToHashSet();
        var texts = new Dictionary<Guid, string>();
        await foreach (var row in source.ReadAsync(ct))
        {
            if (wanted.Contains(row.CaseId) && row.Description is not null)
            {
                texts[row.CaseId] = row.Description;
            }
        }

        var html = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><title>Similarity spot check</title><style>body{font:14px sans-serif;max-width:60em;margin:2em auto}pre{white-space:pre-wrap;background:#f4f4f4;padding:.5em}</style>");
        var number = 0;
        foreach (var sample in samples)
        {
            number++;
            html.Append("<h2>Query ").Append(number).Append("</h2><pre>").Append(Encode(texts, sample.QueryId)).Append("</pre><ol>");
            foreach (var id in sample.NeighbourIds)
            {
                html.Append("<li><pre>").Append(Encode(texts, id)).Append("</pre></li>");
            }

            html.Append("</ol>");
        }

        DataFolderGuard.EnsureFolder(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, string.Empty, ct);
        DataFolderGuard.RestrictToCurrentUser(path, directory: false);
        await File.WriteAllTextAsync(path, html.ToString(), Encoding.UTF8, ct);
        return warnings;
    }

    private static string Encode(Dictionary<Guid, string> texts, Guid id) => WebUtility.HtmlEncode(texts.GetValueOrDefault(id, string.Empty));
}
