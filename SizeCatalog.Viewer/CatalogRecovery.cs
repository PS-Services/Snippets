using Microsoft.Data.Sqlite;
using Snippets.SizeCatalog;

namespace SizeCatalog.Viewer;

/// <summary>Allow SQLite to roll back an interrupted transaction on an isolated copy only.</summary>
internal static class CatalogRecovery
{
    internal static bool Recover(string source, string destination, CancellationToken token)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $".sizecatalog-{Guid.NewGuid():N}.sqlite");
        CheckDestination(destination);
        using var db = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var journal = File.Open(source + "-journal", FileMode.Open, FileAccess.Read, FileShare.Read);
        if (File.Exists(source + "-wal") || File.Exists(source + "-shm"))
            throw new IOException("Close all catalog writers and retry.");
        var stamp = File.GetLastWriteTimeUtc(source);
        var logStamp = File.GetLastWriteTimeUtc(source + "-journal");
        try
        {
            Copy(db, temp, token);
            Copy(journal, temp + "-journal", token);
            if (stamp != File.GetLastWriteTimeUtc(source) || logStamp != File.GetLastWriteTimeUtc(source + "-journal"))
                throw new IOException("The catalog changed during recovery. Close all writers and retry.");
            Validate(temp);
            bool empty = new FileInfo(temp).Length == 0;
            if (empty) Catalog.CreateEmpty(temp + ".empty", token);
            string result = empty ? temp + ".empty" : temp;
            _ = new Inventory(result, "", "", token);
            token.ThrowIfCancellationRequested();
            CheckDestination(destination);
            File.Move(result, destination, overwrite: false);
            return empty;
        }
        finally
        {
            File.Delete(temp + "-journal");
            File.Delete(temp + ".empty");
            File.Delete(temp);
        }
    }

    private static void CheckDestination(string path)
    {
        if (File.Exists(path) || File.Exists(path + "-journal") || File.Exists(path + "-wal") || File.Exists(path + "-shm"))
            throw new IOException("Choose a new file name for the recovered catalog.");
    }

    private static void Copy(Stream input, string path, CancellationToken token)
    {
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[131072];
        int read;
        while ((read = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
        }
    }

    private static void Validate(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA integrity_check";
        if (command.ExecuteScalar() is not "ok" || File.Exists(path + "-journal"))
            throw new InvalidDataException("SQLite could not verify the recovered copy.");
    }
}