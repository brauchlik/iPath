using Microsoft.Data.Sqlite;

namespace iPath.Similarity.Tests.Support;

// A Sqlite file with the few tables and columns the source reads, named as the EF migrations name them. Synthetic text only.
public sealed class SyntheticDatabase : IDisposable
{
    public SyntheticDatabase()
    {
        Folder = Path.Combine(SidecarHost.NewTempFolder(), "db");
        Directory.CreateDirectory(Folder);
        DatabaseFile = Path.Combine(Folder, "ipath.db");
        Execute(
            """
            CREATE TABLE "Groups" ("Id" TEXT PRIMARY KEY, "CommunityId" TEXT NOT NULL);
            CREATE TABLE "Cases" ("Id" TEXT PRIMARY KEY, "GroupId" TEXT NOT NULL, "Title" TEXT NOT NULL, "State" TEXT NOT NULL, "TrashedOn" INTEGER NULL, "Content" TEXT NOT NULL);
            CREATE TABLE "Comments" ("Id" TEXT PRIMARY KEY, "CaseId" TEXT NOT NULL, "DocumentId" TEXT NULL, "Type" TEXT NOT NULL, "Text" TEXT NOT NULL, "PostedOn" INTEGER NOT NULL, "RemovedOn" INTEGER NULL, "NotifiedOn" INTEGER NULL);
            """);
    }

    public string Folder { get; }

    public string DatabaseFile { get; }

    public string ConnectionString => $"Data Source={DatabaseFile}";

    public Guid AddGroup(Guid communityId)
    {
        var id = Guid.NewGuid();
        Execute("INSERT INTO \"Groups\" VALUES ($id, $c)", ("$id", id), ("$c", communityId));
        return id;
    }

    public Guid AddCase(Guid groupId, string title, string? description, string state = "Published", string format = "Plain", string? bodySite = null, bool trashed = false, string? subtitle = null)
    {
        var id = Guid.NewGuid();
        var content = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["Subtitle"] = subtitle,
            ["Description"] = description,
            ["DescriptionFormat"] = format,
            ["BodySiteCode"] = bodySite,
        });
        Execute(
            "INSERT INTO \"Cases\" VALUES ($id, $g, $t, $s, $tr, $c)",
            ("$id", id), ("$g", groupId), ("$t", title), ("$s", state), ("$tr", trashed ? 1L : DBNull.Value), ("$c", content));
        return id;
    }

    // draft (CGRACE1): the comment is still in its grace time, so it has no NotifiedOn and the index must not read it.
    public void AddComment(Guid caseId, string type, string text, Guid? documentId = null, bool removed = false, long postedOn = 1, bool draft = false)
    {
        Execute(
            "INSERT INTO \"Comments\" VALUES ($id, $c, $d, $t, $x, $p, $r, $n)",
            ("$id", Guid.NewGuid()), ("$c", caseId), ("$d", documentId is null ? DBNull.Value : documentId), ("$t", type), ("$x", text), ("$p", postedOn), ("$r", removed ? 1L : DBNull.Value), ("$n", draft ? DBNull.Value : postedOn));
    }

    public void Dispose() => SidecarHost.DeleteTemp(Folder);

    public void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabaseFile, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
