using Microsoft.Data.Sqlite;
using System.IO.Enumeration;

namespace SizeCatalog.Viewer;

internal sealed class Inventory
{
    private readonly string connection;
    private readonly bool modern;
    private readonly Dictionary<string, GitBadge> gitBadges = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string directory;
    private readonly string filename;
    private readonly HashSet<long> visible = [];
    internal bool Filtered => directory.Length + filename.Length != 0;
    public Row[] Devices { get; }
    public bool IsEmpty { get; }
    public long Count { get; }
    public string Database { get; }

    internal Inventory(string path, string directory, string filename, CancellationToken token)
    {
        Database = Path.GetFullPath(path);
        this.directory = directory;
        this.filename = filename;
        connection = new SqliteConnectionStringBuilder { DataSource = Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        long schema = (long)cmd.ExecuteScalar()!;
        modern = schema >= 2;
        if (schema >= 3)
        {
            cmd.CommandText = "SELECT Path,State,Detail,CheckedUtc FROM GitRoots ORDER BY CheckedUtc,Path";
            using var git = cmd.ExecuteReader();
            while (git.Read())
            {
                token.ThrowIfCancellationRequested();
                string state = git.GetString(1);
                gitBadges[git.GetString(0)] = new GitBadge(state, $"Git {state.ToLowerInvariant()} in {git.GetString(2)} (own status checked {git.GetString(3)})");
            }
        }
        cmd.CommandText = "SELECT NOT EXISTS(SELECT 1 FROM Folders) AND NOT EXISTS(SELECT 1 FROM Files)";
        IsEmpty = (long)cmd.ExecuteScalar()! == 1;
        cmd.CommandText = "SELECT count(*) FROM Files";
        Count = Filtered ? Find(db, token) : (long)cmd.ExecuteScalar()!;
        var roots = Folders(db, null, 1, token);
        Devices = roots.GroupBy(r => DeviceName(r.Path), StringComparer.OrdinalIgnoreCase)
            .Select(g => new Row(0, g.Key, 0, g.Sum(r => r.Logical),
                g.Count() == 1 ? g.First().Physical : null, "", "", "", Roots: g.ToArray())).ToArray();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA trusted_schema=OFF";
        cmd.ExecuteNonQuery();
        return db;
    }

    private static string DeviceName(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\" + string.Join('\\', path[2..].Split('\\').Take(2));
        return path.Length >= 2 && path[1] == ':' ? path[..2] : "/";
    }

    private static bool Matches(string text, string pattern) =>
        pattern.AsSpan().IndexOfAny('*', '?') >= 0
            ? FileSystemName.MatchesSimpleExpression(pattern, text, ignoreCase: true)
            : text.Contains(pattern, StringComparison.OrdinalIgnoreCase);

    /// <summary>Finds matching file counts and the folder IDs needed to display matching branches.</summary>
    /// <remarks>2027-01-01. TR-SIZECATALOG-VIEW-001 / ac-view-tr. Filter and walk ancestors in SQLite.</remarks>
    private long Find(SqliteConnection db, CancellationToken token)
    {
        db.CreateFunction("folder_matches", (string path) => MatchPath(path, directory, token));
        db.CreateFunction("file_matches", (string path) => MatchPath(Row.Leaf(path), filename, token));
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            WITH RECURSIVE
            matched(Id) AS MATERIALIZED (
                SELECT Id FROM Folders WHERE folder_matches(Path)
            ),
            hits(Id, FileCount) AS MATERIALIZED (
                SELECT f.FolderId, count(*) FROM matched m JOIN Files f ON f.FolderId=m.Id
                WHERE file_matches(f.Path)
                GROUP BY f.FolderId
            ),
            branches(Id) AS (
                SELECT Id FROM matched WHERE $showFolders
                UNION SELECT Id FROM hits
                UNION SELECT f.ParentId FROM branches b JOIN Folders f ON f.Id=b.Id
                WHERE f.ParentId IS NOT NULL
            )
            SELECT b.Id, coalesce(h.FileCount, 0) FROM branches b LEFT JOIN hits h ON h.Id=b.Id
            """;
        cmd.Parameters.AddWithValue("$showFolders", filename.Length == 0);
        long count = 0;
        try
        {
            token.ThrowIfCancellationRequested();
            using var rows = cmd.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                visible.Add(rows.GetInt64(0));
                count += rows.GetInt64(1);
            }
        }
        catch (SqliteException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        return count;
    }

    private static bool MatchPath(string path, string pattern, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Matches(path, pattern);
    }

    private string Columns(bool file) => !modern ? "NULL,NULL,NULL,NULL" :
        (file ? "PhysicalBytes" : "TotalPhysicalBytes") + ",coalesce(OwnerName,OwnerId),ModifiedUtc,AttributeNames";

    private List<Row> Folders(SqliteConnection db, long? parent, int level, CancellationToken token)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT Id,Path,TotalBytes,{Columns(false)} FROM Folders WHERE ParentId IS $id ORDER BY Path COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$id", (object?)parent ?? DBNull.Value);
        using var rows = cmd.ExecuteReader();
        var result = new List<Row>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if (!Filtered || visible.Contains(rows.GetInt64(0))) result.Add(Read(rows, level, false));
        }
        return result;
    }

    private Row Read(SqliteDataReader r, int level, bool file)
    {
        string Text(int index) => r.IsDBNull(index) ? "" : r.GetString(index);
        string path = r.GetString(1);
        return new Row(r.GetInt64(0), path, level, r.GetInt64(2),
            r.IsDBNull(3) ? null : r.GetInt64(3), Text(4), Text(5), Text(6), file)
        {
            Git = !file && gitBadges.TryGetValue(path, out var badge) ? badge : GitBadge.None,
        };
    }

    internal Row? FindScope(string path)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT Id,Path,TotalBytes,{Columns(false)} FROM Folders WHERE Path=$path";
        cmd.Parameters.AddWithValue("$path", path);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Read(reader, 0, false) : null;
    }

    public List<Row> Children(Row parent, CancellationToken token)
    {
        if (parent.Roots != null) return [.. parent.Roots];
        using var db = Open();
        var result = Folders(db, parent.Id, parent.Level + 1, token);
        if (parent.Level == 0) result = result.ConvertAll(r => r with { ScopeChild = true });
        if (!Matches(parent.Path, directory)) return result;
        using var cmd = db.CreateCommand();
        if (filename.Length != 0)
            db.CreateFunction("file_matches", (string path) => Matches(Row.Leaf(path), filename));
        string predicate = filename.Length != 0 ? " AND file_matches(Path)" : "";
        cmd.CommandText = $"SELECT FolderId,Path,SizeBytes,{Columns(true)} FROM Files WHERE FolderId=$id{predicate} ORDER BY Path COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$id", parent.Id);
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            result.Add(Read(rows, parent.Level + 1, true) with { ScopeChild = parent.Level == 0 });
        }
        return result;
    }
}
