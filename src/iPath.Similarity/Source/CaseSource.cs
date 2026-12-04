using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace iPath.Similarity.Source;

public enum SourceProvider
{
    Sqlite,
    Postgres,
}

// Description: title, subtitle and description (SUB1). Assessment: the text of the case's final-assessment comments (Comment.Type =
// FinalAssessment on the case itself, not removed), oldest first. Topography is the three-character ICD-O site (C34).
public sealed record CaseRecord(Guid CaseId, Guid GroupId, Guid CommunityId, string? Topography, string? Description, string? Assessment);

public interface ICaseSource
{
    IAsyncEnumerable<CaseRecord> ReadAsync(CancellationToken ct);
}

public sealed record SourceSettings(SourceProvider Provider, string ConnectionString)
{
    public const string SectionName = "Source";

    public static SourceSettings FromConfiguration(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        if (!Enum.TryParse<SourceProvider>(section["Provider"], ignoreCase: true, out var provider) || string.IsNullOrWhiteSpace(section["ConnectionString"]))
        {
            throw new InvalidOperationException($"'{SectionName}:Provider' (Sqlite or Postgres) and '{SectionName}:ConnectionString' must be set explicitly; the index command never reads the web host's own connection string.");
        }

        return new SourceSettings(provider, section["ConnectionString"]!);
    }
}

// Opens the iPath database for reading only and refuses to go on when the session turns out writable.
public static class ReadOnlyConnection
{
    public static async Task<DbConnection> OpenAsync(SourceSettings settings, CancellationToken ct)
    {
        switch (settings.Provider)
        {
            case SourceProvider.Sqlite:
            {
                var builder = new SqliteConnectionStringBuilder(settings.ConnectionString) { Mode = SqliteOpenMode.ReadOnly, Pooling = false };
                if (!File.Exists(builder.DataSource))
                {
                    throw new InvalidOperationException("The Sqlite database file does not exist; the index command never creates one.");
                }

                var connection = new SqliteConnection(builder.ToString());
                await connection.OpenAsync(ct);
                await using var pragma = connection.CreateCommand();
                pragma.CommandText = "PRAGMA query_only = ON";
                await pragma.ExecuteNonQueryAsync(ct);
                return connection;
            }

            case SourceProvider.Postgres:
            {
                var builder = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Pooling = false };
                builder.Options = $"{builder.Options} -c default_transaction_read_only=on".Trim();
                var connection = new NpgsqlConnection(builder.ToString());
                await connection.OpenAsync(ct);
                await using var check = connection.CreateCommand();
                check.CommandText = "SHOW transaction_read_only";
                if (!string.Equals((string?)await check.ExecuteScalarAsync(ct), "on", StringComparison.OrdinalIgnoreCase))
                {
                    await connection.DisposeAsync();
                    throw new InvalidOperationException("The database session is not read-only; the index command refuses to go on.");
                }

                return connection;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(settings));
        }
    }
}

// Reads the cases that were published once (Published, Unpublished; not drafts, removed or trashed) page by page, keyed by id.
// Table and column names are the ones EF Core writes: as is for Sqlite, snake_case for Postgres (UseSnakeCaseNamingConvention).
public sealed class SqlCaseSource(SourceSettings settings, int pageSize = 500) : ICaseSource
{
    public async IAsyncEnumerable<CaseRecord> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var connection = await ReadOnlyConnection.OpenAsync(settings, ct);
        var names = new Names(settings.Provider);
        var after = Guid.Empty;
        while (true)
        {
            var page = await ReadCasesAsync(connection, names, after, ct);
            if (page.Count == 0)
            {
                yield break;
            }

            var last = page[^1].CaseId;
            var assessments = await ReadAssessmentsAsync(connection, names, after, last, ct);
            foreach (var row in page)
            {
                var title = row.Title?.Trim();
                var description = CaseText.Clean(row.Description, row.IsHtml);
                var joined = string.Join("\n\n", new[] { title, CaseText.Clean(row.Subtitle, false), description }.Where(s => !string.IsNullOrWhiteSpace(s)));
                yield return new CaseRecord(
                    row.CaseId,
                    row.GroupId,
                    row.CommunityId,
                    row.Topography,
                    joined.Length == 0 ? null : joined,
                    assessments.TryGetValue(row.CaseId, out var parts) ? string.Join("\n\n", parts) : null);
            }

            after = last;
        }
    }

    private async Task<List<CaseRow>> ReadCasesAsync(DbConnection connection, Names n, Guid after, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT c.{n.C("Id")}, c.{n.C("GroupId")}, g.{n.C("CommunityId")}, c.{n.C("Title")}, {n.ContentText("c")} " +
            $"FROM {n.T("Cases")} c JOIN {n.T("Groups")} g ON g.{n.C("Id")} = c.{n.C("GroupId")} " +
            $"WHERE c.{n.C("State")} IN ('Published', 'Unpublished') AND c.{n.C("TrashedOn")} IS NULL AND c.{n.C("Id")} > @after " +
            $"ORDER BY c.{n.C("Id")} LIMIT @n";
        AddParameter(command, "@after", after);
        AddParameter(command, "@n", pageSize);
        var rows = new List<CaseRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var content = reader.IsDBNull(4) ? (Subtitle: (string?)null, Description: (string?)null, IsHtml: false, Topography: (string?)null) : ParseContent(reader.GetString(4));
            rows.Add(new CaseRow(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetString(3), content.Subtitle, content.Description, content.IsHtml, content.Topography));
        }

        return rows;
    }

    private static async Task<Dictionary<Guid, List<string>>> ReadAssessmentsAsync(DbConnection connection, Names n, Guid after, Guid last, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT m.{n.C("CaseId")}, m.{n.C("Text")} FROM {n.T("Comments")} m " +
            // CGRACE1: a draft (a comment still in its grace time, its author's alone) is not read; NotifiedOn is set when a comment is published (imports and older rows have it).
            $"WHERE m.{n.C("Type")} = 'FinalAssessment' AND m.{n.C("DocumentId")} IS NULL AND m.{n.C("RemovedOn")} IS NULL AND m.{n.C("NotifiedOn")} IS NOT NULL " +
            $"AND m.{n.C("CaseId")} > @after AND m.{n.C("CaseId")} <= @last ORDER BY m.{n.C("CaseId")}, m.{n.C("PostedOn")}";
        AddParameter(command, "@after", after);
        AddParameter(command, "@last", last);
        var result = new Dictionary<Guid, List<string>>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var text = reader.IsDBNull(1) ? null : reader.GetString(1).Trim();
            if (!string.IsNullOrEmpty(text))
            {
                var id = reader.GetGuid(0);
                if (!result.TryGetValue(id, out var list))
                {
                    result[id] = list = [];
                }

                list.Add(text);
            }
        }

        return result;
    }

    private static (string? Subtitle, string? Description, bool IsHtml, string? Topography) ParseContent(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        string? Read(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var site = Read("BodySiteCode")?.Trim().ToUpperInvariant();
        return (Read("Subtitle"), Read("Description"), Read("DescriptionFormat") == "LegacyHtml", site is { Length: >= 3 } ? site[..3] : null);
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed record CaseRow(Guid CaseId, Guid GroupId, Guid CommunityId, string? Title, string? Subtitle, string? Description, bool IsHtml, string? Topography);

    private sealed class Names(SourceProvider provider)
    {
        public string T(string table) => Quote(provider == SourceProvider.Sqlite ? table : Snake(table));

        public string C(string column) => Quote(provider == SourceProvider.Sqlite ? column : Snake(column));

        public string ContentText(string alias) => provider == SourceProvider.Sqlite ? $"{alias}.{C("Content")}" : $"{alias}.{C("Content")}::text";

        private static string Quote(string name) => $"\"{name}\"";

        private static string Snake(string name) =>
            string.Concat(name.Select((ch, i) => i > 0 && char.IsUpper(ch) ? "_" + char.ToLowerInvariant(ch) : char.ToLowerInvariant(ch).ToString()));
    }
}

public static partial class CaseText
{
    // A text that makes a pattern time out is treated as having no text rather than stalling the run.
    // A legacy description is the old iPath's HTML: tags are dropped, entities decoded, whitespace collapsed. Plain text is
    // only trimmed and collapsed.
    public static string? Clean(string? text, bool isHtml)
    {
        try
        {
            return CleanCore(text, isHtml);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static string? CleanCore(string? text, bool isHtml)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text;
        if (isHtml)
        {
            value = Blocks().Replace(value, " ");
            value = LineBreaks().Replace(value, "\n");
            value = Tags().Replace(value, " ");
            value = WebUtility.HtmlDecode(value);
        }

        var builder = new StringBuilder(value.Length);
        foreach (var line in value.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'))
        {
            var collapsed = Spaces().Replace(line, " ").Trim();
            if (collapsed.Length > 0)
            {
                builder.Append(collapsed).Append('\n');
            }
        }

        var cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned.Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Blocks();

    [GeneratedRegex(@"<\s*(br\s*/?|/p|/div|/li|/tr|/h[1-6])\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t ]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Spaces();
}
