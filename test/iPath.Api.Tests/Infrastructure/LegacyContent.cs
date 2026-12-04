using System.Net;
using System.Text;
using iPath.Application.Files;
using iPath.Application.LegacyImport;
using MySqlConnector;

namespace iPath.Api.Tests.Infrastructure;

// Synthetic content of the old iPath, stored as the PHP code stored it (double-encoded through latin1); never real
// data. The tables are the legacy definitions (CREATE TABLE of the dump), so the import's queries meet the real shape.
// objects and annotation come with every legacy database (LegacyMySql), since the user import reads their senders.
public sealed class LegacyContent(string connectionString)
{
    private static readonly string[] Tables =
    [
        """
        CREATE TABLE `community` (
          `id` int(10) unsigned NOT NULL AUTO_INCREMENT,
          `name` varchar(127) DEFAULT NULL,
          `description` text,
          `created_by` int(11) DEFAULT NULL,
          `created_on` datetime DEFAULT NULL,
          `modified_by` int(11) DEFAULT NULL,
          `modified_on` datetime DEFAULT NULL,
          `status` int(11) DEFAULT NULL,
          `base_url` varchar(255) DEFAULT NULL,
          PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """,
        """
        CREATE TABLE `community_group` (
          `community_id` int(11) DEFAULT NULL,
          `group_id` int(11) DEFAULT NULL,
          `link_status` tinyint(4) DEFAULT NULL,
          `created_by` int(11) DEFAULT NULL,
          `created_on` datetime DEFAULT NULL
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """,
        """
        CREATE TABLE `groups` (
          `id` int(11) NOT NULL DEFAULT '0',
          `name` varchar(64) DEFAULT NULL,
          `info` text,
          `type` int(11) DEFAULT NULL,
          `status` int(11) DEFAULT NULL,
          `entered` datetime DEFAULT NULL,
          `modified` datetime DEFAULT NULL,
          `language` varchar(16) DEFAULT NULL,
          `oldid` int(11) DEFAULT NULL,
          PRIMARY KEY (`id`),
          KEY `idx_groups_name` (`name`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """,
        """
        CREATE TABLE `lastvisit` (
          `id` int(11) NOT NULL AUTO_INCREMENT,
          `user_id` int(11) DEFAULT NULL,
          `object_id` int(11) DEFAULT NULL,
          `visitdate` datetime DEFAULT NULL,
          UNIQUE KEY `id` (`id`),
          UNIQUE KEY `uc_userobject` (`user_id`,`object_id`),
          KEY `idx_lastvisit_oid` (`object_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8
        """,
    ];

    public string ConnectionString { get; } = connectionString;

    public static async Task<LegacyContent> CreateAsync(LegacyMySql legacy, CancellationToken ct)
    {
        var connectionString = await legacy.CreateDatabaseAsync(ct);
        foreach (var table in Tables)
        {
            await LegacyMySql.ExecuteAsync(connectionString, table, ct);
        }

        return new LegacyContent(connectionString);
    }

    public Task AddCommunityAsync(int id, string name, CancellationToken ct, string? description = null) =>
        InsertAsync("INSERT INTO community (id, name, description, status) VALUES (@id, CONVERT(@name USING latin1), CONVERT(@description USING latin1), 0)", ct, ("@id", id), Text("@name", name), Text("@description", description ?? "Synthetic community."));

    public async Task AddGroupAsync(int id, string name, CancellationToken ct, params int[] communityIds)
    {
        await InsertAsync("INSERT INTO `groups` (id, name, type, status, entered) VALUES (@id, CONVERT(@name USING latin1), 0, 0, '2015-03-01 10:00:00')", ct, ("@id", id), Text("@name", name));
        foreach (var community in communityIds)
        {
            await InsertAsync("INSERT INTO community_group (community_id, group_id) VALUES (@c, @g)", ct, ("@c", community), ("@g", id));
        }
    }

    public Task AddMemberAsync(int groupId, int userId, int status, CancellationToken ct) =>
        InsertAsync("INSERT INTO group_member (group_id, user_id, status, sendmail) VALUES (@g, @u, @s, 0)", ct, ("@g", groupId), ("@u", userId), ("@s", status));

    // GroupId null: a child that names no group (the PHP code took it from the top parent), found through TopParent.
    public Task AddObjectAsync(
        int id,
        string legacyClass,
        int? groupId,
        int? parentId,
        int senderId,
        string data,
        CancellationToken ct,
        int status = 0,
        int sortNr = 0,
        int? topParent = null,
        string entered = "2016-05-04 14:30:00") =>
        InsertAsync(
            "INSERT INTO objects (id, type_id, sender_id, group_id, parent_id, status, data, entered, sort_nr, class, topparent_id) "
            + "VALUES (@id, 0, @sender, @group, @parent, @status, CONVERT(@data USING latin1), @entered, @sort, @class, @top)",
            ct,
            ("@id", id),
            ("@sender", senderId),
            ("@group", groupId),
            ("@parent", parentId),
            ("@status", status),
            Text("@data", data),
            ("@entered", entered),
            ("@sort", sortNr),
            ("@class", legacyClass),
            ("@top", topParent));

    public Task SetObjectDataAsync(int id, string data, CancellationToken ct) =>
        InsertAsync("UPDATE objects SET data = CONVERT(@data USING latin1) WHERE id = @id", ct, ("@id", id), Text("@data", data));

    public Task AddAnnotationAsync(int id, int objectId, int senderId, string text, CancellationToken ct, int status = 0, string? type = null, string entered = "2016-05-05 09:15:00") =>
        InsertAsync(
            "INSERT INTO annotation (id, object_id, sender_id, status, data, entered) VALUES (@id, @object, @sender, @status, CONVERT(@data USING latin1), @entered)",
            ct,
            ("@id", id),
            ("@object", objectId),
            ("@sender", senderId),
            ("@status", status),
            ("@entered", entered),
            Text("@data", $"<data><text><![CDATA[{text}]]></text>{(type is null ? string.Empty : $"<type>{type}</type>")}</data>"));

    // A legacy last visit; a second call for the same user and object changes its date (the table is unique on both).
    public Task SetLastVisitAsync(int userId, int objectId, string visitDate, CancellationToken ct) =>
        InsertAsync(
            "INSERT INTO lastvisit (user_id, object_id, visitdate) VALUES (@u, @o, @d) ON DUPLICATE KEY UPDATE visitdate = @d",
            ct,
            ("@u", userId),
            ("@o", objectId),
            ("@d", visitDate));

    public Task ExecuteAsync(string sql, CancellationToken ct) => LegacyMySql.ExecuteAsync(ConnectionString, sql, ct);

    public static string CaseData(string title, string? description = null, string? subtitle = null) =>
        $"<data><title><![CDATA[{title}]]></title>{(subtitle is null ? string.Empty : $"<subtitle><![CDATA[{subtitle}]]></subtitle>")}"
        + $"<description><![CDATA[{description ?? string.Empty}]]></description><casestat>3</casestat></data>";

    public static string SlideData(string? title, string url) =>
        $"<data>{(title is null ? string.Empty : $"<title><![CDATA[{title}]]></title>")}<slideurl><![CDATA[{url}]]></slideurl><description></description></data>";

    public static string FolderData(string title) => $"<data><title><![CDATA[{title}]]></title><description></description></data>";

    public static string ImageData(string fileName, string mimeType, string? description = null, string? comment = null, string? magnification = null) =>
        $"<data><filename>{WebUtility.HtmlEncode(fileName)}</filename><origname>{WebUtility.HtmlEncode(fileName)}</origname><mimetype>{mimeType}</mimetype>"
        + (description is null ? string.Empty : $"<description><![CDATA[{description}]]></description>")
        + (comment is null ? string.Empty : $"<comment><![CDATA[{comment}]]></comment>")
        + (magnification is null ? string.Empty : $"<magnification><![CDATA[{magnification}]]></magnification>")
        + "</data>";

    public static string FileData(string? fileName, string? originalName, string? mimeType, string? description = null) =>
        "<data>"
        + (fileName is null ? string.Empty : $"<filename>{WebUtility.HtmlEncode(fileName)}</filename>")
        + (originalName is null ? string.Empty : $"<origname>{WebUtility.HtmlEncode(originalName)}</origname>")
        + (mimeType is null ? string.Empty : $"<mimetype>{mimeType}</mimetype>")
        + (description is null ? string.Empty : $"<description><![CDATA[{description}]]></description>")
        + "</data>";

    private static (string, object?) Text(string name, string value) => (name, Encoding.UTF8.GetBytes(value));

    private async Task InsertAsync(string sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new MySqlConnection(new MySqlConnectionStringBuilder(ConnectionString) { CharacterSet = "utf8mb4" }.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            if (value is byte[] bytes)
            {
                command.Parameters.Add(name, MySqlDbType.Blob).Value = bytes;
            }
            else
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }
        }

        await command.ExecuteNonQueryAsync(ct);
    }
}

// The migration store in tests: originals by legacy object id, a missing one, or one that throws when read.
public sealed class FakeLegacyImages : ILegacyImageSource
{
    private readonly Dictionary<int, Func<Stream>> _images = [];
    private readonly HashSet<int> _unreadable = [];

    public bool IsConfigured { get; set; } = true;

    public List<LegacyImageKey> Requested { get; } = [];

    public void Add(int legacyId, byte[] content) => _images[legacyId] = () => new MemoryStream(content, writable: false);

    public void Add(int legacyId, Func<Stream> open) => _images[legacyId] = open;

    public void Unreadable(int legacyId) => _unreadable.Add(legacyId);

    public Task<Stream?> OpenAsync(LegacyImageKey key, CancellationToken ct)
    {
        lock (Requested)
        {
            Requested.Add(key);
        }

        if (_unreadable.Contains(key.ObjectId))
        {
            throw new IOException("Synthetic read failure.");
        }

        return Task.FromResult(_images.TryGetValue(key.ObjectId, out var open) ? open() : null);
    }
}

// A stream of Length zero bytes that is never held in memory: an "oversized" original.
public sealed class ZeroStream(long length) : Stream
{
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = (int)Math.Min(count, length - _position);
        Array.Clear(buffer, offset, read);
        _position += read;
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

// The primary store with a switch: writes fail as a full disk would, so a local write failure can be told apart from
// an unreadable source.
public sealed class FaultyBlobStorage(IBlobStorage inner, FaultyBlobStorage.Switch faults) : IBlobStorage
{
    public string DefaultProfileId => inner.DefaultProfileId;

    public Task<StoredBlob> WriteAsync(string key, Stream content, CancellationToken ct) =>
        faults.FailWrites ? throw new IOException("Synthetic disk full.") : inner.WriteAsync(key, content, ct);

    // STORE3: the profile-aware calls reach the real storage too (the import writes into the community's profile).
    public IReadOnlyCollection<string> ProfileIds => inner.ProfileIds;

    public bool IsReadOnly(string profileId) => inner.IsReadOnly(profileId);

    public Task<StoredBlob> WriteAsync(string? profileId, string key, Stream content, CancellationToken ct) =>
        faults.FailWrites ? throw new IOException("Synthetic disk full.") : inner.WriteAsync(profileId, key, content, ct);

    public Task<StoredBlob> WriteAsync(string? profileId, string key, BlobPlacement? placement, Stream content, CancellationToken ct) =>
        faults.FailWrites ? throw new IOException("Synthetic disk full.") : inner.WriteAsync(profileId, key, placement, content, ct);

    public Task<Stream?> OpenReadAsync(string profileId, string key, CancellationToken ct) => inner.OpenReadAsync(profileId, key, ct);

    public Task DeleteAsync(string profileId, string key, CancellationToken ct) => inner.DeleteAsync(profileId, key, ct);

    public sealed class Switch
    {
        public volatile bool FailWrites;
    }
}

// A source stream that never delivers a byte: only the per-original time limit ends the read.
public sealed class HangingStream : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => 0;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
