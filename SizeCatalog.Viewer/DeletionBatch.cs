using Microsoft.Data.Sqlite;
using System.Globalization;

namespace SizeCatalog.Viewer;

internal sealed class DeletionBatch
{
    internal sealed record Item(string Target, string Path, bool Directory, long Bytes, long Created, long Modified, long? Logical, long? Physical);
    private readonly List<Item> items = [];
    internal string Token { get; } = Guid.NewGuid().ToString("N");
    internal string Database { get; }
    internal Row[] Targets { get; }
    internal int Files => items.Count(i => !i.Directory);
    internal int Folders => items.Count - Files;
    internal long Bytes => items.Sum(i => i.Bytes);
    internal DateTime Expires { get; } = DateTime.UtcNow.AddMinutes(5);

    internal static bool Contains(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative) && !relative.Equals("..", StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal DeletionBatch(string database, Row[] targets, CancellationToken token, bool skipBlocked = false)
    {
        SkipBlocked = skipBlocked;
        Database = database;
        Targets = targets;
        if (targets.Length == 0) throw new InvalidOperationException("No rows marked.");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = "PRAGMA trusted_schema=OFF; SELECT Path FROM Folders WHERE ParentId IS NULL";
        var roots = new List<string>();
        using (var rows = query.ExecuteReader())
            while (rows.Read()) roots.Add(rows.GetString(0));
        query.Parameters.AddWithValue("$path", "");
        foreach (var row in targets)
        {
            token.ThrowIfCancellationRequested();
            var path = row.Path;
            if (!row.CanMark || !Path.IsPathFullyQualified(path) || !Path.GetFullPath(path).Equals(path, StringComparison.Ordinal)
                || !roots.Any(root => Contains(root, path)) || roots.Any(root => Contains(path, root))
                || Contains(path, database) || Contains(path, Environment.CurrentDirectory))
            {
                Blocked.Add(new(path, path, "Validate target", "Protected root, invalid path, or folder containing the catalog or working directory. Unmark this target.", null, null));
                continue;
            }
            if (CheckParents(path)) Visit(path, row.File ? new FileInfo(path) : new DirectoryInfo(path), query, token);
        }
    }

    internal sealed record Problem(string Target, string Path, string Operation, string Reason, long? Logical, long? Physical)
    {
        public override string ToString() => $"{Operation}   ·   {Path}\n{Reason}\n{Sizes(Logical, Physical)}\nMarked under {Target}";
    }

    internal static string Sizes(long? logical, long? physical)
        => $"{Size(logical)} logical   ·   {Size(physical)} physical";

    private static string Size(long? bytes) => bytes == null ? "Unknown" : Row.Format(bytes);
    internal List<Problem> Blocked { get; } = [];
    internal List<string> Retained { get; } = [];
    internal List<Item> Eligible => items;
    internal long? PhysicalBytes => items.Any(i => !i.Directory && !i.Physical.HasValue)
        ? null : items.Sum(i => i.Directory ? 0 : i.Physical.GetValueOrDefault());
    internal bool CanDelete => items.Count > 0 && (Blocked.Count == 0 || SkipBlocked);
    internal bool SkipBlocked { get; }

    private static string Explain(Exception error) => error switch
    {
        UnauthorizedAccessException => $"Access denied for {Environment.UserName} (0x{error.HResult:X8}). Check permissions for this operation.",
        FileNotFoundException or DirectoryNotFoundException => "Path no longer exists. Refresh its parent and review again.",
        _ => $"{error.Message} (0x{error.HResult:X8})",
    };

    private bool CheckParents(string path)
    {
        for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
        {
            try { RejectLink(parent); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Blocked.Add(new(path, parent.FullName, "Check ancestor", Explain(ex), null, null));
                return false;
            }
        }
        return true;
    }

    private static void RejectLink(FileSystemInfo info)
    {
        var attributes = File.GetAttributes(info.FullName);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Link or junction. The viewer will not follow or delete it.");
        if (attributes.HasFlag(FileAttributes.Directory) != (info is DirectoryInfo))
            throw new IOException("The item type changed. Refresh its parent and review again.");
    }

    /// <summary>2027-01-01. Inspect siblings independently. Only completely verified subtrees contribute a deletable directory.</summary>
    private void Visit(string target, FileSystemInfo info, SqliteCommand query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string operation = "Read metadata";
        Item? item = null;
        int before = Blocked.Count;
        try
        {
            RejectLink(info);
            info.Refresh();
            item = Snapshot(target, info);
            var mismatch = CompareCatalog(query, item, out var measured);
            item = measured;
            if (mismatch != null)
                Blocked.Add(new(target, info.FullName, "Compare with catalog", mismatch + " Refresh the parent and review again.", item.Logical, item.Physical));
            if (info is DirectoryInfo directory)
            {
                operation = "List folder contents";
                foreach (var child in directory.EnumerateFileSystemInfos().OrderBy(x => x.Name, StringComparer.Ordinal))
                    Visit(target, child, query, token);
            }
            else if (OperatingSystem.IsWindows() && info.Attributes.HasFlag(FileAttributes.ReadOnly))
                Blocked.Add(new(target, info.FullName, "Check file attributes", "Read-only file. The viewer will not clear this attribute.", item.Bytes, item.Physical));

            if (Blocked.Count == before) items.Add(item);
            else if (info is DirectoryInfo && mismatch == null) Retained.Add(info.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool folder = info is DirectoryInfo;
            Blocked.Add(new(target, info.FullName, operation, Explain(ex) +
                (folder ? " Contents could not be verified. This folder and its contents will stay." : ""),
                folder ? null : item?.Bytes, folder ? null : item?.Physical));
        }
    }

    private static string? CompareCatalog(SqliteCommand query, Item item, out Item measured)
    {
        query.CommandText = item.Directory
            ? "SELECT TotalBytes, CreatedUtc, ModifiedUtc, TotalPhysicalBytes FROM Folders WHERE Path=$path AND ParentId IS NOT NULL"
            : "SELECT SizeBytes, CreatedUtc, ModifiedUtc, PhysicalBytes FROM Files WHERE Path=$path";
        query.Parameters[0].Value = item.Path;
        using var r = query.ExecuteReader();
        measured = item;
        if (!r.Read()) return "No matching entry in the catalog.";
        measured = item with { Logical = r.GetInt64(0), Physical = r.IsDBNull(3) ? null : r.GetInt64(3) };
        if (!item.Directory && measured.Logical != item.Bytes)
        {
            measured = item with { Logical = item.Bytes };
            return $"Size changed from {r.GetInt64(0):N0} to {item.Bytes:N0} bytes.";
        }
        if (r.IsDBNull(1) || r.IsDBNull(2)) return "Catalog timestamps are missing.";
        string created = new DateTime(item.Created, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
        string modified = new DateTime(item.Modified, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
        if (!string.Equals(r.GetString(1), created, StringComparison.Ordinal)) return $"Creation time changed from {r.GetString(1)} to {created}.";
        if (!string.Equals(r.GetString(2), modified, StringComparison.Ordinal)) return $"Modification time changed from {r.GetString(2)} to {modified}.";
        return null;
    }

    private static Item Snapshot(string target, FileSystemInfo info) => new(target, info.FullName, info is DirectoryInfo,
        info is FileInfo file ? file.Length : 0, info.CreationTimeUtc.Ticks, info.LastWriteTimeUtc.Ticks, (info as FileInfo)?.Length, null);

    internal int DeletedFiles { get; private set; }
    internal int DeletedFolders { get; private set; }
    internal long DeletedBytes { get; private set; }
    internal long? DeletedPhysical { get; private set; } = 0;
    internal List<Problem> Failures { get; } = [];

    internal void Delete(CancellationToken token)
    {
        if (!CanDelete) throw new InvalidOperationException("Review the eligible subset before deletion.");
        var current = new DeletionBatch(Database, Targets, token, SkipBlocked);
        if (DateTime.UtcNow >= Expires || !items.SequenceEqual(current.items) || !Blocked.SequenceEqual(current.Blocked)
            || !Retained.SequenceEqual(current.Retained, StringComparer.Ordinal))
            throw new IOException("Review expired or contents changed. Review again.");
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                DeleteOne(item);
                if (item.Directory) DeletedFolders++;
                else { DeletedFiles++; DeletedBytes += item.Bytes; DeletedPhysical += item.Physical; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Failures.Add(new(item.Target, item.Path, "Delete", Explain(ex), item.Logical, item.Physical));
                if (!SkipBlocked) throw;
            }
        }
    }

    private static void DeleteOne(Item item)
    {
        FileSystemInfo info = item.Directory ? new DirectoryInfo(item.Path) : new FileInfo(item.Path);
        for (var parent = Directory.GetParent(item.Path); parent != null; parent = parent.Parent)
            RejectLink(parent);
        RejectLink(info);
        var actual = Snapshot(item.Target, info);
        if (actual.Created != item.Created && OperatingSystem.IsWindows() ||
            !item.Directory && (actual.Bytes != item.Bytes || actual.Modified != item.Modified || actual.Created != item.Created))
            throw new IOException("Item changed after review. Refresh and review again.");
        info.Delete();
    }
}
