using System.Threading.Channels;
using GPS.SimpleThreading.Blocks;

namespace Snippets.SizeCatalog;

public sealed class Catalog
{
    private sealed record Folder(long Id, long? Parent, string Path);
    internal sealed record Entry(long FolderId, string Path, long Bytes, long? Parent = null,
        bool Directory = false, string? Issue = null, Metadata? Info = null, bool Complete = true);

    public static string[] SystemRoots() => DriveInfo.GetDrives()
        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram && d.IsReady)
        .Select(d => d.RootDirectory.FullName).ToArray();

    public static void CreateEmpty(string databasePath, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(databasePath);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (new FileStream(staged, FileMode.CreateNew, FileAccess.Write)) { }
        try
        {
            using (var store = new CatalogStore(staged, false))
                store.CommitEmpty(cancellationToken);
            File.Move(staged, path, overwrite: false);
        }
        finally { File.Delete(staged); }
    }

    public static Task<CatalogResult> PopulateEmptyAsync(IEnumerable<string> roots, string databasePath,
        int workerCount = 4, CancellationToken cancellationToken = default)
        => StartAsync(roots, databasePath, workerCount, cancellationToken, true, populate: true);

    public static Task<CatalogResult> CreateAsync(IEnumerable<string> roots, string databasePath,
        int workerCount = 4, CancellationToken cancellationToken = default)
        => StartAsync(roots, databasePath, workerCount, cancellationToken, false);

    /// <summary>Replaces an existing catalog's roots and inventory in one transaction.</summary>
    /// <remarks>2027-01-01. FR-SIZECATALOG-VIEW-001 / ac-view-fr. Cancellation before commit preserves the old inventory.</remarks>
    public static Task<CatalogResult> ReplaceRootsAsync(IEnumerable<string> roots, string databasePath,
        int workerCount = 4, CancellationToken cancellationToken = default, Action<ScanProgress>? progress = null)
        => StartAsync(roots, databasePath, workerCount, cancellationToken, true, progress: progress, replaceRoots: true);

    public static Task<CatalogResult> RefreshAsync(string databasePath, int workerCount = 4,
        CancellationToken cancellationToken = default, IEnumerable<string>? roots = null)
        => StartAsync(roots, databasePath, workerCount, cancellationToken, true);

    public static Task<CatalogResult> RefreshFoldersAsync(string databasePath, IEnumerable<string> folders,
        int workerCount = 4, CancellationToken cancellationToken = default)
        => StartAsync(folders ?? throw new ArgumentNullException(nameof(folders)), databasePath,
            workerCount, cancellationToken, true, true);

    public static Task<CatalogResult> CreateAsync(IEnumerable<string> roots, string databasePath,
        int workerCount, CancellationToken cancellationToken, Action<ScanProgress> progress)
        => StartAsync(roots, databasePath, workerCount, cancellationToken, false, progress: progress);

    public static Task<CatalogResult> PopulateEmptyAsync(IEnumerable<string> roots, string databasePath,
        int workerCount, CancellationToken cancellationToken, Action<ScanProgress> progress)
        => StartAsync(roots, databasePath, workerCount, cancellationToken, true, populate: true, progress: progress);

    public static Task<CatalogResult> RefreshAsync(string databasePath, int workerCount,
        CancellationToken cancellationToken, IEnumerable<string>? roots, Action<ScanProgress> progress)
        => StartAsync(roots, databasePath, workerCount, cancellationToken, true, progress: progress);

    /// <summary>Refresh only the requested subtrees and report enumeration and commit phases.</summary>
    public static Task<CatalogResult> RefreshFoldersAsync(string databasePath, IEnumerable<string> folders,
        int workerCount, CancellationToken cancellationToken, Action<ScanProgress> progress)
        => StartAsync(folders ?? throw new ArgumentNullException(nameof(folders)), databasePath,
            workerCount, cancellationToken, true, subset: true, progress: progress);

    private static async Task<CatalogResult> StartAsync(IEnumerable<string>? roots, string databasePath,
        int workerCount, CancellationToken cancellationToken, bool refresh, bool subset = false, bool populate = false,
        Action<ScanProgress>? progress = null, bool replaceRoots = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workerCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workerCount, 256);
        var comparison = CatalogStore.PathComparer;
        var scan = new Catalog(Path.GetFullPath(databasePath), comparison)
        {
            partialScan = subset,
            initialScan = populate,
            replaceExistingRoots = replaceRoots,
            reporter = progress == null ? null : new ScanReporter(progress),
        };
        return await scan.RunAsync(roots, workerCount, cancellationToken, refresh).ConfigureAwait(false);
    }

    private bool partialScan, initialScan, replaceExistingRoots;
    private ScanReporter? reporter;
    private readonly string output;
    private readonly StringComparer comparer;
    private readonly HashSet<string> excluded;

    private Catalog(string output, StringComparer comparer)
    {
        this.output = output;
        this.comparer = comparer;
        excluded = new(comparer) { output, output + "-journal", output + "-wal", output + "-shm" };
    }

    private readonly Channel<Folder> queue = Channel.CreateUnbounded<Folder>();
    private readonly Channel<Entry> entries = Channel.CreateBounded<Entry>(8192);
    private long lastId = 0;
    private long pending = 0;
    private void Enqueue(long? parent, string path)
    {
        Interlocked.Increment(ref pending);
        queue.Writer.TryWrite(new Folder(Interlocked.Increment(ref lastId), parent, path));
    }

    async Task<int> ScanAsync(int workerId, CancellationTokenSource stop)
    {
        var token = stop.Token;
        try
        {
            await foreach (var folder in queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                var directory = new DirectoryInfo(folder.Path);
                Metadata? info = null;
                bool complete = false;
                try
                {
                    if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Skipped directory reparse point");
                    info = Metadata.Read(directory);
                    foreach (var item in directory.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        var path = item.FullName;
                        if (excluded.Contains(path)) continue;
                        Entry entry;
                        try
                        {
                            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                                (item is DirectoryInfo || item.LinkTarget != null))
                                entry = new(folder.Id, path, 0, Issue: "Skipped directory reparse point or symbolic link");
                            else if (item is DirectoryInfo)
                            {
                                Enqueue(folder.Id, path);
                                continue;
                            }
                            else
                            {
                                var size = ((FileInfo)item).Length;
                                entry = new(folder.Id, path, size, Info: Metadata.Read(item));
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            entry = new(folder.Id, path, 0, Issue: ex.Message);
                        }
                        await entries.Writer.WriteAsync(entry, token).ConfigureAwait(false);
                    }
                    complete = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await entries.Writer.WriteAsync(new(folder.Id, folder.Path, 0, Issue: ex.Message), token).ConfigureAwait(false);
                }
                await entries.Writer.WriteAsync(new(folder.Id, folder.Path, 0, folder.Parent, Directory: true, Info: info, Complete: complete), token).ConfigureAwait(false);
                if (Interlocked.Decrement(ref pending) == 0) queue.Writer.TryComplete();
            }
            return workerId;
        }
        catch (Exception ex)
        {
            entries.Writer.TryComplete(ex);
            await stop.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    private string[] SelectRoots(IEnumerable<string>? roots, bool refresh)
    {
        if (refresh && !partialScan && !initialScan && !replaceExistingRoots)
        {
            var previous = CatalogStore.Roots(output);
            if (roots != null && !previous.ToHashSet(comparer).SetEquals(roots.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))))
                throw new ArgumentException("Refresh must use the original catalog roots.", nameof(roots));
            roots = previous;
        }
        roots ??= [];
        var selected = roots.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(comparer).ToArray();
        foreach (var root in selected)
        {
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException(root);
            if (new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Cannot scan a directory reparse point as a root.");
            Enqueue(null, root);
        }
        if (pending == 0)
            throw new ArgumentException("No scan roots available.", nameof(roots));

        return selected;
    }

    private async Task<CatalogResult> RunAsync(IEnumerable<string>? roots, int workerCount, CancellationToken cancellationToken, bool refresh)
    {
        var selected = SelectRoots(roots, refresh);
        cancellationToken.ThrowIfCancellationRequested();
        if (refresh)
            return await WriteAsync(output, selected, workerCount, cancellationToken, true).ConfigureAwait(false);

        if (File.Exists(output)) throw new IOException($"The file '{output}' already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var staged = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        excluded.UnionWith([staged, staged + "-journal", staged + "-wal", staged + "-shm"]);
        using (new FileStream(staged, FileMode.CreateNew, FileAccess.Write)) { }
        try
        {
            var result = await WriteAsync(staged, selected, workerCount, cancellationToken, false).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged, output, overwrite: false);
            return result with { DatabasePath = output };
        }
        finally { File.Delete(staged); }
    }

    private async Task<CatalogResult> WriteAsync(string path, string[] selected, int workerCount, CancellationToken cancellationToken, bool refresh)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var store = new CatalogStore(path, refresh);
        if (partialScan) store.ValidateSelection(selected);
        if (initialScan) store.RequireEmpty();

        // GPS waits synchronously inside ExecuteAsync. Keep that wait off the SQLite consumer.
        var workers = Task.Run(async () =>
        {
            try
            {
                var block = new ThreadBlock<int, int>(id => ScanAsync(id, stop));
                block.AddRange(Enumerable.Range(1, workerCount));
                block.LockList();
                await block.ExecuteAsync(workerCount).ConfigureAwait(false);
                if (!block.Exceptions.IsEmpty || block.Results.Count != workerCount || pending != 0)
                    throw new InvalidOperationException("Incomplete worker block.", block.Exceptions.Values.FirstOrDefault()?.exception);
                entries.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                entries.Writer.TryComplete(ex);
                throw;
            }
        }, CancellationToken.None);

        try
        {
            await foreach (var entry in entries.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                store.Insert(entry);
                reporter?.Observe(entry);
            }
            await workers.ConfigureAwait(false);
            await store.CaptureGitAsync(replaceExistingRoots ? [] : selected, workerCount, cancellationToken, reporter).ConfigureAwait(false);
            return store.Finish(workerCount, cancellationToken, reporter, replaceExistingRoots);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await workers.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
