using System.Collections.Concurrent;

namespace Snippets.SizeCatalog;

internal sealed partial class CatalogStore
{
    internal static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly HashSet<string> gitRoots = new(PathComparer);

    /// <summary>2027-01-01. Inspect worktrees found by the scan and cataloged ancestors of partial refresh roots.</summary>
    internal async Task CaptureGitAsync(string[] selected, int workers, CancellationToken token, ScanReporter? reporter)
    {
        using var ancestor = Command("""
            SELECT Path FROM Folders WHERE Path=$path
            UNION ALL SELECT Path FROM Folders WHERE Path COLLATE catalog_path=$path
            LIMIT 1
            """, "$path");
        foreach (var root in selected)
        {
            for (var path = Path.GetDirectoryName(root); path != null; path = Path.GetDirectoryName(path))
            {
                token.ThrowIfCancellationRequested();
                ancestor.Parameters[0].Value = path;
                if (Path.Exists(Path.Combine(path, ".git")) &&
                    ancestor.ExecuteScalar() is string catalogPath)
                    gitRoots.Add(catalogPath);
            }
        }

        if (gitRoots.Count == 0) return;
        reporter?.Phase("Checking Git working trees");
        var states = new ConcurrentDictionary<string, string>(PathComparer);
        await Parallel.ForEachAsync(gitRoots,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Min(workers, 4), CancellationToken = token },
            async (folder, ct) => states[folder] = await GitStatus.ReadAsync(folder, ct).ConfigureAwait(false)).ConfigureAwait(false);
        using var save = Command("INSERT INTO GitObserved(Path,OwnState,CheckedUtc) VALUES ($path,$state,$utc)",
            "$path", "$state", "$utc");
        save.Parameters[2].Value = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var item in states)
        {
            token.ThrowIfCancellationRequested();
            save.Parameters[0].Value = item.Key;
            save.Parameters[1].Value = item.Value;
            save.ExecuteNonQuery();
        }
    }

    /// <summary>Reconciles Git snapshots with folder changes in the catalog transaction.</summary>
    /// <remarks>2027-01-01. TR-SIZECATALOG-SCAN-001 / ac-scan-tr. Match Windows path aliases when reconciling snapshots.</remarks>
    private void SaveGit(CancellationToken token)
    {
        using var count = Command("SELECT EXISTS(SELECT 1 FROM GitRoots) OR EXISTS(SELECT 1 FROM GitObserved)");
        if ((long)count.ExecuteScalar()! == 0) return;
        ReconcileGitRows();
        SaveEffectiveGitStates(token);
    }

    private void ReconcileGitRows()
    {
        string collation = OperatingSystem.IsWindows() ? "COLLATE catalog_path" : "";
        if (OperatingSystem.IsWindows())
            Execute("""
                CREATE INDEX temp.ScannedGitPath ON Scanned(Path COLLATE catalog_path) WHERE Complete=1;
                CREATE INDEX temp.ObservedGitPath ON GitObserved(Path COLLATE catalog_path);
                """);
        Execute($"""
            DELETE FROM GitRoots
            WHERE (NOT EXISTS (SELECT 1 FROM Folders f WHERE f.Path=GitRoots.Path)
                   AND NOT EXISTS (SELECT 1 FROM Folders f WHERE f.Path {collation}=GitRoots.Path))
               OR (EXISTS (SELECT 1 FROM Scanned s WHERE s.Path {collation}=GitRoots.Path AND s.Complete=1)
                   AND NOT EXISTS (SELECT 1 FROM GitObserved o WHERE o.Path {collation}=GitRoots.Path))
               OR EXISTS (SELECT 1 FROM GitObserved o
                          WHERE o.Path {collation}=GitRoots.Path AND o.Path<>GitRoots.Path);
            INSERT INTO GitRoots(Path,OwnState,State,Detail,CheckedUtc)
            SELECT Path,OwnState,OwnState,Path,CheckedUtc FROM GitObserved WHERE true
            ON CONFLICT(Path) DO UPDATE SET OwnState=excluded.OwnState,CheckedUtc=excluded.CheckedUtc;
            """);
    }

    private void SaveEffectiveGitStates(CancellationToken token)
    {
        var own = new Dictionary<string, string>(PathComparer);
        var paths = new List<string>();
        using (var query = Command("SELECT Path,OwnState FROM GitRoots ORDER BY CheckedUtc,Path"))
        using (var rows = query.ExecuteReader())
        {
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = rows.GetString(0);
                paths.Add(path);
                own[path] = rows.GetString(1);
            }
        }

        static int Severity(string value) => value switch { "Dirty" => 2, "Unknown" => 1, _ => 0 };
        var effective = own.ToDictionary(entry => entry.Key, entry => (State: entry.Value, Source: entry.Key),
            PathComparer);
        foreach (var entry in own)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Value is "Clean") continue;
            for (var parent = Path.GetDirectoryName(entry.Key); parent != null; parent = Path.GetDirectoryName(parent))
            {
                if (effective.TryGetValue(parent, out var old) && Severity(entry.Value) > Severity(old.State))
                    effective[parent] = (entry.Value, entry.Key);
            }
        }

        using var save = Command("""
            UPDATE GitRoots SET State=$state,Detail=$detail
            WHERE Path=$path AND (State,Detail) IS NOT ($state,$detail)
            """, "$path", "$state", "$detail");
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            var status = effective[path];
            save.Parameters[0].Value = path;
            save.Parameters[1].Value = status.State;
            save.Parameters[2].Value = status.Source;
            save.ExecuteNonQuery();
        }
    }
}
