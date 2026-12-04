using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace iPath.Similarity.Storage;

public sealed record StoredEntry(string Model, string TextHash);

public sealed record SearchHit(Guid CaseId, SimilarityKind Kind, double Score);

// The sidecar's own sqlite-vec file. It holds ids, the kind, the model name, a hash of the text and the vector; the text itself
// is never written. One connection, serialised: writes are rare and short next to the embedding calls.
public sealed class VectorStore : IDisposable
{
    private readonly SqliteConnection connection;
    private readonly SemaphoreSlim gate = new(1, 1);

    private VectorStore(SqliteConnection connection) => this.connection = connection;

    public int Dimension { get; private set; }

    public static async Task<VectorStore> OpenAsync(string file, string model, string keyFingerprint, CancellationToken ct)
    {
        var folder = Path.GetDirectoryName(file)!;
        DataFolderGuard.EnsureFolder(folder);
        var isNew = !File.Exists(file);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        await connection.OpenAsync(ct);
        connection.EnableExtensions(true);
        connection.LoadExtension(NativeExtension.VecPath());
        connection.EnableExtensions(false);
        if (isNew)
        {
            DataFolderGuard.RestrictToCurrentUser(file, directory: false);
        }

        var store = new VectorStore(connection);
        await store.InitialiseAsync(model, keyFingerprint, ct);
        foreach (var sidecarFile in new[] { file + "-wal", file + "-shm" }.Where(File.Exists))
        {
            DataFolderGuard.RestrictToCurrentUser(sidecarFile, directory: false);
        }

        return store;
    }

    public async Task<StoredEntry?> GetAsync(Guid caseId, SimilarityKind kind, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var command = Command("SELECT model, text_hash FROM entries WHERE case_id = $c AND kind = $k", ("$c", Id(caseId)), ("$k", kind.ToString()));
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? new StoredEntry(reader.GetString(0), reader.GetString(1)) : null;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task UpsertAsync(Guid caseId, SimilarityKind kind, string model, string textHash, float[] vector, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await EnsureTablesAsync(vector.Length, ct);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
            var rowId = await RowIdAsync(caseId, kind, ct);
            if (rowId is { } existing)
            {
                await Command($"DELETE FROM {Table(kind)} WHERE rowid = $r", ("$r", existing)).ExecuteNonQueryAsync(ct);
                await Command("UPDATE entries SET model = $m, text_hash = $h WHERE id = $r", ("$m", model), ("$h", textHash), ("$r", existing)).ExecuteNonQueryAsync(ct);
            }
            else
            {
                await Command("INSERT INTO entries (case_id, kind, model, text_hash) VALUES ($c, $k, $m, $h)", ("$c", Id(caseId)), ("$k", kind.ToString()), ("$m", model), ("$h", textHash)).ExecuteNonQueryAsync(ct);
                rowId = (long)(await Command("SELECT last_insert_rowid()").ExecuteScalarAsync(ct))!;
            }

            await Command($"INSERT INTO {Table(kind)} (rowid, embedding) VALUES ($r, $v)", ("$r", rowId!.Value), ("$v", ToBlob(vector))).ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> DeleteAsync(Guid caseId, SimilarityKind? kind, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var removed = 0;
            foreach (var each in kind is { } one ? [one] : Enum.GetValues<SimilarityKind>())
            {
                if (await RowIdAsync(caseId, each, ct) is not { } rowId)
                {
                    continue;
                }

                await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
                if (Dimension > 0)
                {
                    await Command($"DELETE FROM {Table(each)} WHERE rowid = $r", ("$r", rowId)).ExecuteNonQueryAsync(ct);
                }

                await Command("DELETE FROM entries WHERE id = $r", ("$r", rowId)).ExecuteNonQueryAsync(ct);
                await transaction.CommitAsync(ct);
                removed++;
            }

            return removed;
        }
        finally
        {
            gate.Release();
        }
    }

    // target: the kind to search in. By id the query is the stored vector of (caseId, kind); the case's own entry of the query's
    // kind is left out of the result, its entry of the other kind is not (that is how the description-to-assessment rank is read).
    public async Task<IReadOnlyList<SearchHit>?> SearchByIdAsync(Guid caseId, SimilarityKind kind, SimilarityKind target, int k, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (Dimension == 0 || await RowIdAsync(caseId, kind, ct) is not { } rowId)
            {
                return null;
            }

            await using var fetch = Command($"SELECT embedding FROM {Table(kind)} WHERE rowid = $r", ("$r", rowId));
            if (await fetch.ExecuteScalarAsync(ct) is not byte[] blob)
            {
                return null;
            }

            var hits = await KnnAsync(blob, target, k + 1, ct);
            return hits.Where(h => !(h.CaseId == caseId && h.Kind == kind)).Take(k).ToList();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(float[] query, SimilarityKind target, int k, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            return Dimension == 0 || query.Length != Dimension ? [] : await KnnAsync(ToBlob(query), target, k, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<(IReadOnlyList<(Guid CaseId, SimilarityKind Kind)> Items, long? Next)> ListAsync(long after, int limit, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var items = new List<(Guid, SimilarityKind)>();
            var last = after;
            await using var command = Command("SELECT id, case_id, kind FROM entries WHERE id > $a ORDER BY id LIMIT $l", ("$a", after), ("$l", (long)limit));
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                last = reader.GetInt64(0);
                items.Add((Guid.Parse(reader.GetString(1)), Enum.Parse<SimilarityKind>(reader.GetString(2))));
            }

            return (items, items.Count == limit ? last : null);
        }
        finally
        {
            gate.Release();
        }
    }

    // Deleted rows are overwritten (secure_delete) and the file is rewritten, so removed vectors do not linger in free pages or the wal.
    public async Task CompactAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await CompactCoreAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> CountAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            return Convert.ToInt32(await Command("SELECT COUNT(*) FROM entries").ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        connection.Dispose();
        gate.Dispose();
    }

    // Vector search is cosine distance; the score returned is the cosine similarity (1 - distance).
    private async Task<List<SearchHit>> KnnAsync(byte[] query, SimilarityKind target, int k, CancellationToken ct)
    {
        var hits = new List<SearchHit>();
        await using var command = Command(
            $"SELECT e.case_id, e.kind, v.distance FROM {Table(target)} v JOIN entries e ON e.id = v.rowid WHERE v.embedding MATCH $q AND k = $k ORDER BY v.distance",
            ("$q", query), ("$k", (long)k));
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            hits.Add(new SearchHit(Guid.Parse(reader.GetString(0)), Enum.Parse<SimilarityKind>(reader.GetString(1)), 1.0 - reader.GetDouble(2)));
        }

        return hits;
    }

    private async Task CompactCoreAsync(CancellationToken ct)
    {
        await Command("PRAGMA wal_checkpoint(TRUNCATE)").ExecuteNonQueryAsync(ct);
        await Command("VACUUM").ExecuteNonQueryAsync(ct);
        await Command("PRAGMA wal_checkpoint(TRUNCATE)").ExecuteNonQueryAsync(ct);
    }

    private async Task InitialiseAsync(string model, string keyFingerprint, CancellationToken ct)
    {
        await Command("PRAGMA secure_delete = ON").ExecuteNonQueryAsync(ct);
        await Command("PRAGMA journal_mode = WAL").ExecuteNonQueryAsync(ct);
        await Command("CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)").ExecuteNonQueryAsync(ct);
        await Command("CREATE TABLE IF NOT EXISTS entries (id INTEGER PRIMARY KEY AUTOINCREMENT, case_id TEXT NOT NULL, kind TEXT NOT NULL, model TEXT NOT NULL, text_hash TEXT NOT NULL, UNIQUE (case_id, kind))").ExecuteNonQueryAsync(ct);
        var storedModel = await MetaAsync("model", ct);
        var storedKey = await MetaAsync("key_fingerprint", ct);
        var wiped = false;
        if ((storedModel is not null && storedModel != model) || (storedKey is not null && storedKey != keyFingerprint))
        {
            await WipeAsync(ct);
            wiped = true;
        }

        await SetMetaAsync("model", model, ct);
        await SetMetaAsync("key_fingerprint", keyFingerprint, ct);
        Dimension = int.Parse(await MetaAsync("dimension", ct) ?? "0", CultureInfo.InvariantCulture);
        if (wiped)
        {
            await CompactCoreAsync(ct);
        }
    }

    // A model or hash-key change means a full rebuild: the old vectors are not comparable with the new ones and may differ in size, and
    // the stored hashes no longer match.
    private async Task WipeAsync(CancellationToken ct)
    {
        foreach (var kind in Enum.GetValues<SimilarityKind>())
        {
            await Command($"DROP TABLE IF EXISTS {Table(kind)}").ExecuteNonQueryAsync(ct);
        }

        await Command("DELETE FROM entries").ExecuteNonQueryAsync(ct);
        await Command("DELETE FROM meta WHERE key = 'dimension'").ExecuteNonQueryAsync(ct);
    }

    private async Task EnsureTablesAsync(int dimension, CancellationToken ct)
    {
        if (Dimension == dimension)
        {
            return;
        }

        if (Dimension != 0)
        {
            throw new InvalidOperationException($"The embedding has {dimension} dimensions; the index was built with {Dimension}.");
        }

        foreach (var kind in Enum.GetValues<SimilarityKind>())
        {
            await Command($"CREATE VIRTUAL TABLE IF NOT EXISTS {Table(kind)} USING vec0(embedding float[{dimension}] distance_metric=cosine)").ExecuteNonQueryAsync(ct);
        }

        await SetMetaAsync("dimension", dimension.ToString(CultureInfo.InvariantCulture), ct);
        Dimension = dimension;
    }

    private async Task<long?> RowIdAsync(Guid caseId, SimilarityKind kind, CancellationToken ct) =>
        await Command("SELECT id FROM entries WHERE case_id = $c AND kind = $k", ("$c", Id(caseId)), ("$k", kind.ToString())).ExecuteScalarAsync(ct) as long?;

    private async Task<string?> MetaAsync(string key, CancellationToken ct) =>
        await Command("SELECT value FROM meta WHERE key = $k", ("$k", key)).ExecuteScalarAsync(ct) as string;

    private Task SetMetaAsync(string key, string value, CancellationToken ct) =>
        Command("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value", ("$k", key), ("$v", value)).ExecuteNonQueryAsync(ct);

    private SqliteCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static string Table(SimilarityKind kind) => kind == SimilarityKind.Description ? "vec_description" : "vec_assessment";

    private static string Id(Guid caseId) => caseId.ToString("D");

    private static byte[] ToBlob(float[] vector) => MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();
}
