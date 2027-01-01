using Microsoft.Data.Sqlite;

namespace Snippets.SizeCatalog;

internal sealed partial class CatalogStore : IDisposable
{
    private readonly string _path;
    private readonly SqliteConnection _db;
    private readonly SqliteTransaction _transaction;
    private readonly SqliteCommand _file, _folder, _issue;

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false, Mode = mode }.ToString());
        db.Open();
        return db;
    }

    internal static string[] Roots(string path)
    {
        using var db = Open(path, SqliteOpenMode.ReadOnly);
        using var query = db.CreateCommand();
        query.CommandText = "SELECT Path FROM Folders WHERE ParentId IS NULL";
        using var reader = query.ExecuteReader();
        var roots = new List<string>();
        while (reader.Read()) roots.Add(reader.GetString(0));
        return roots.ToArray();
    }

    public CatalogStore(string path, bool refresh)
    {
        _path = path;
        _db = Open(path, SqliteOpenMode.ReadWrite);
        try
        {
            _db.CreateCollation("catalog_path", PathComparer.Compare);
            _transaction = _db.BeginTransaction();
            Initialize(refresh);
            _file = Command("INSERT INTO Observed VALUES ($id,$path,$value,$PhysicalBytes,$LinkKey,$Attributes,$AttributeNames,$CreatedUtc,$ModifiedUtc,$OwnerId,$OwnerName,$GroupId,$Permissions)",
                "$id", "$path", "$value", "$PhysicalBytes", "$LinkKey", "$Attributes", "$AttributeNames", "$CreatedUtc", "$ModifiedUtc", "$OwnerId", "$OwnerName", "$GroupId", "$Permissions");
            _folder = Command("INSERT INTO Scanned VALUES ($id,$path,$parent,$complete,$Attributes,$AttributeNames,$CreatedUtc,$ModifiedUtc,$OwnerId,$OwnerName,$GroupId,$Permissions)",
                "$id", "$path", "$parent", "$complete", "$Attributes", "$AttributeNames", "$CreatedUtc", "$ModifiedUtc", "$OwnerId", "$OwnerName", "$GroupId", "$Permissions");
            _issue = Command("INSERT INTO Problems VALUES ($id,$path,$value)", "$id", "$path", "$value");
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }

    public void CommitEmpty(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _transaction.Commit();
    }

    public void RequireEmpty()
    {
        using var check = Command("SELECT EXISTS(SELECT 1 FROM Folders) OR EXISTS(SELECT 1 FROM Files) OR EXISTS(SELECT 1 FROM Issues)");
        if ((long)check.ExecuteScalar()! != 0)
            throw new InvalidOperationException("This catalog already contains data. Refresh it or select a new file.");
    }

    public void ValidateSelection(string[] folders)
    {
        Execute("CREATE TEMP TABLE Selected(Path TEXT PRIMARY KEY)");
        using var add = Command("INSERT INTO Selected VALUES ($path)", "$path");
        foreach (var folder in folders)
        {
            add.Parameters[0].Value = folder;
            add.ExecuteNonQuery();
        }
        using var check = Command("""
            WITH RECURSIVE ancestors(Id) AS (
                SELECT ParentId FROM Folders JOIN Selected USING(Path)
                UNION SELECT f.ParentId FROM Folders f JOIN ancestors a ON a.Id=f.Id
            )
            SELECT count(*) FROM Folders JOIN Selected USING(Path)
            WHERE NOT EXISTS(SELECT 1 FROM ancestors WHERE ancestors.Id=Folders.Id)
            """);
        if ((long)check.ExecuteScalar()! != folders.Length)
            throw new ArgumentException("Select existing, non-overlapping catalog folders.", nameof(folders));
    }

    private void Initialize(bool refresh)
    {
        if (!refresh) Execute("""
            CREATE TABLE Folders(Id INTEGER PRIMARY KEY, ParentId INTEGER REFERENCES Folders(Id) DEFERRABLE INITIALLY DEFERRED,
                Path TEXT NOT NULL, DirectBytes INTEGER NOT NULL, TotalBytes INTEGER NOT NULL);
            CREATE INDEX FoldersByParent ON Folders(ParentId);
            CREATE TABLE Files(FolderId INTEGER NOT NULL, Path TEXT NOT NULL, SizeBytes INTEGER NOT NULL);
            CREATE INDEX FilesByFolder ON Files(FolderId);
            CREATE TABLE Issues(FolderId INTEGER NOT NULL, Path TEXT NOT NULL, Message TEXT NOT NULL);
            """);
        using var version = Command("PRAGMA user_version");
        switch ((long)version.ExecuteScalar()!)
        {
            case 0:
                Execute("""
                    CREATE UNIQUE INDEX FilePaths ON Files(Path);
                    CREATE UNIQUE INDEX FolderPaths ON Folders(Path);
                    ALTER TABLE Files ADD LogicalBytes INTEGER GENERATED ALWAYS AS (SizeBytes) VIRTUAL;
                    ALTER TABLE Folders ADD DirectLogicalBytes INTEGER GENERATED ALWAYS AS (DirectBytes) VIRTUAL;
                    ALTER TABLE Folders ADD TotalLogicalBytes INTEGER GENERATED ALWAYS AS (TotalBytes) VIRTUAL;
                    ALTER TABLE Folders ADD DirectPhysicalBytes INTEGER;
                    ALTER TABLE Folders ADD TotalPhysicalBytes INTEGER;
                    PRAGMA user_version=2;
                    """);
                foreach (var column in "PhysicalBytes INTEGER, LinkKey TEXT, Attributes INTEGER, AttributeNames TEXT, CreatedUtc TEXT, ModifiedUtc TEXT, OwnerId TEXT, OwnerName TEXT, GroupId TEXT, Permissions TEXT".Split(", ", StringSplitOptions.None))
                {
                    Execute("ALTER TABLE Files ADD " + column);
                    if (column is not ("PhysicalBytes INTEGER" or "LinkKey TEXT"))
                        Execute("ALTER TABLE Folders ADD " + column);
                }
                break;
            case 2:
            case 3: break;
            default: throw new InvalidDataException("Unsupported catalog version.");
        }
        Execute("""
            CREATE TABLE IF NOT EXISTS GitRoots(Path TEXT PRIMARY KEY,OwnState TEXT NOT NULL,State TEXT NOT NULL,Detail TEXT NOT NULL,CheckedUtc TEXT NOT NULL);
            PRAGMA user_version=3;
            CREATE TEMP TABLE GitObserved(Path TEXT PRIMARY KEY,OwnState TEXT NOT NULL,CheckedUtc TEXT NOT NULL);
            CREATE TEMP TABLE Observed(FolderId INTEGER, Path TEXT PRIMARY KEY, SizeBytes INTEGER, PhysicalBytes INTEGER, LinkKey TEXT, Attributes INTEGER, AttributeNames TEXT, CreatedUtc TEXT, ModifiedUtc TEXT, OwnerId TEXT, OwnerName TEXT, GroupId TEXT, Permissions TEXT);
            CREATE TEMP TABLE Scanned(Id INTEGER PRIMARY KEY, Path TEXT UNIQUE, ParentId INTEGER, Complete INTEGER, Attributes INTEGER, AttributeNames TEXT, CreatedUtc TEXT, ModifiedUtc TEXT, OwnerId TEXT, OwnerName TEXT, GroupId TEXT, Permissions TEXT);
            CREATE TEMP TABLE Problems(FolderId INTEGER, Path TEXT, Message TEXT);
            CREATE INDEX temp.ProblemPaths ON Problems(Path);
            CREATE TEMP TABLE Counts(Name TEXT PRIMARY KEY,Value INTEGER);
            """);
    }

    private void Execute(string sql)
    {
        using var command = Command(sql);
        command.ExecuteNonQuery();
    }

    private void Script(string name)
    {
        using var reader = new StreamReader(typeof(CatalogStore).Assembly.GetManifestResourceStream(name)!);
        Execute(reader.ReadToEnd());
    }

    private SqliteCommand Command(string sql, params string[] names)
    {
        var command = _db.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        foreach (var name in names) command.Parameters.AddWithValue(name, DBNull.Value);
        return command;
    }


    public void Insert(Catalog.Entry entry)
    {
        var info = entry.Info;
        if (entry.Issue == null && Path.GetFileName(entry.Path).Equals(".git",
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            Path.GetDirectoryName(entry.Path) is string repo)
            gitRoots.Add(repo);
        if ((entry.Issue ?? info?.Error) is string issue)
        {
            _issue.Parameters[0].Value = entry.FolderId;
            _issue.Parameters[1].Value = entry.Path;
            _issue.Parameters[2].Value = issue;
            _issue.ExecuteNonQuery();
            if (entry.Issue != null) return;
        }
        var cmd = entry.Directory ? _folder : _file;
        cmd.Parameters[0].Value = entry.FolderId;
        cmd.Parameters[1].Value = entry.Path;
        if (entry.Directory)
        {
            cmd.Parameters[2].Value = (object?)entry.Parent ?? DBNull.Value;
            cmd.Parameters[3].Value = entry.Complete;
        }
        else
        {
            cmd.Parameters[2].Value = entry.Bytes;
            cmd.Parameters[3].Value = (object?)info?.PhysicalBytes ?? DBNull.Value;
            cmd.Parameters[4].Value = (object?)info?.LinkKey ?? DBNull.Value;
        }
        int index = entry.Directory ? 4 : 5;
        cmd.Parameters[index++].Value = (object?)info?.Attributes ?? DBNull.Value;
        cmd.Parameters[index++].Value = (object?)info?.AttributeNames ?? DBNull.Value;
        cmd.Parameters[index++].Value = (object?)info?.CreatedUtc ?? DBNull.Value;
        cmd.Parameters[index++].Value = (object?)info?.ModifiedUtc ?? DBNull.Value;
        cmd.Parameters[index++].Value = (object?)info?.OwnerId ?? DBNull.Value;
        cmd.Parameters[index++].Value = (object?)info?.OwnerName ?? DBNull.Value;
        cmd.Parameters[index++].Value = (object?)info?.GroupId ?? DBNull.Value;
        cmd.Parameters[index++].Value = (object?)info?.Permissions ?? DBNull.Value;
        cmd.ExecuteNonQuery();
    }

    public CatalogResult Finish(int workers, CancellationToken token, ScanReporter? reporter, bool replaceRoots)
    {
        // Interrupt long SQLite statements. Stop listening before commit so it can finish atomically.
        CatalogResult result;
        using (token.Register(() => SQLitePCL.raw.sqlite3_interrupt(_db.Handle)))
        {
            try { result = Reconcile(workers, token, reporter, replaceRoots); }
            catch (SqliteException ex) when (token.IsCancellationRequested && ex.SqliteErrorCode == 9)
            {
                throw new OperationCanceledException("Catalog update interrupted.", ex, token);
            }
        }
        token.ThrowIfCancellationRequested();
        _transaction.Commit();
        return result;
    }

    private CatalogResult Reconcile(int workers, CancellationToken token, ScanReporter? reporter, bool replaceRoots)
    {
        token.ThrowIfCancellationRequested();
        reporter?.Phase(replaceRoots ? "Replacing catalog roots" : "Merging records");
        if (replaceRoots)
            Execute("""
                INSERT INTO Counts SELECT 'replaced',count(*) FROM Files;
                DELETE FROM GitRoots;
                DELETE FROM Issues;
                DELETE FROM Files;
                DELETE FROM Folders;
                """);
        token.ThrowIfCancellationRequested();
        Script("Merge.sql");
        SaveGit(token);
        token.ThrowIfCancellationRequested();
        reporter?.Phase("Calculating folder totals");
        Script("Totals.sql");
        token.ThrowIfCancellationRequested();
        reporter?.Phase("Saving catalog");
        using var query = Command("""
            SELECT count(*),(SELECT count(*) FROM Folders),coalesce(sum(SizeBytes),0),
                (SELECT count(*) FROM Issues),
                CASE WHEN count(*)=count(PhysicalBytes) THEN
                    coalesce(sum(PhysicalBytes) FILTER(WHERE LinkKey IS NULL),0) +
                    (SELECT coalesce(sum(Bytes),0) FROM
                        (SELECT max(PhysicalBytes) Bytes FROM Files WHERE LinkKey IS NOT NULL GROUP BY LinkKey)) END,
                (SELECT Value FROM Counts WHERE Name='added'),
                (SELECT Value FROM Counts WHERE Name='updated'),
                (SELECT Value FROM Counts WHERE Name='deleted') +
                    coalesce((SELECT Value FROM Counts WHERE Name='replaced'),0)
            FROM Files
            """);
        using var row = query.ExecuteReader();
        row.Read();
        var result = new CatalogResult(_path, row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), workers)
        {
            TotalPhysicalBytes = row.IsDBNull(4) ? null : row.GetInt64(4),
            AddedFiles = row.GetInt64(5), UpdatedFiles = row.GetInt64(6), DeletedFiles = row.GetInt64(7),
        };
        row.Close();
        return result;
    }

    public void Dispose()
    {
        _file.Dispose();
        _folder.Dispose();
        _issue.Dispose();
        _transaction.Dispose();
        _db.Dispose();
    }
}
