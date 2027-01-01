using System.Management.Automation;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using IOPath = System.IO.Path;

namespace Snippets.SizeCatalog.PowerShell;

[Cmdlet(VerbsCommon.New, "SizeCatalog", DefaultParameterSetName = "Path")]
[OutputType(typeof(CatalogResult))]
public sealed class NewSizeCatalogCommand : PSCmdlet, IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    [Parameter(Position = 0, ParameterSetName = "Path")]
    [ValidateNotNullOrEmpty]
    public string Path { get; set; } = ".";

    [Parameter(Mandatory = true, ParameterSetName = "Drive")]
    [ValidateNotNullOrEmpty]
    public string Drive { get; set; } = "";

    [Parameter(Mandatory = true, ParameterSetName = "System")]
    public SwitchParameter System { get; set; }

    [Parameter(Mandatory = true, ParameterSetName = "Empty")]
    public SwitchParameter Empty { get; set; }

    [Parameter(ParameterSetName = "Path")]
    [Parameter(ParameterSetName = "Drive")]
    [Parameter(ParameterSetName = "System")]
    public SwitchParameter Refresh { get; set; }

    [Parameter]
    [Alias("OutputPath")]
    [ValidateNotNullOrEmpty]
    public string DatabasePath { get; set; } = "SizeCatalog.sqlite";

    [Parameter]
    [ValidateRange(1, 256)]
    public int WorkerCount { get; set; } = 4;

    private string Resolve(string path)
    {
        var resolved = SessionState.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out _);
        if (!string.Equals(provider.Name, "FileSystem", StringComparison.OrdinalIgnoreCase)) throw new PSArgumentException("Expected a filesystem path.", nameof(path));
        return resolved;
    }

    private static bool IsEmptyCatalog(string path)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA trusted_schema=OFF;
                SELECT (SELECT user_version FROM pragma_user_version) IN (2,3)
                    AND NOT EXISTS(SELECT 1 FROM Folders)
                    AND NOT EXISTS(SELECT 1 FROM Files)
                    AND NOT EXISTS(SELECT 1 FROM Issues)
                """;
            return (long)command.ExecuteScalar()! == 1;
        }
        catch (SqliteException) { return false; }
    }

    protected override void ProcessRecord()
    {
        var output = Resolve(DatabasePath);
        if (Directory.Exists(output)) output = IOPath.Combine(output, "SizeCatalog.sqlite");
        if (ParameterSetName is "Empty")
        {
            if (!Empty) throw new PSArgumentException("Specify -Empty to create an empty catalog.", nameof(Empty));
            Catalog.CreateEmpty(output, _stop.Token);
            WriteObject(new CatalogResult(output, 0, 0, 0, 0, 0) { TotalPhysicalBytes = 0 });
            return;
        }
        string[] roots;
        if (string.Equals(ParameterSetName, "System", StringComparison.Ordinal))
        {
            if (!System) throw new PSArgumentException("Specify -System to scan all local drives.", nameof(System));
            roots = Catalog.SystemRoots();
        }
        else if (string.Equals(ParameterSetName, "Drive", StringComparison.Ordinal))
        {
            var drive = Drive;
            if (OperatingSystem.IsWindows() && drive.TrimEnd(':').Length == 1)
                drive = drive.TrimEnd(':') + @":\";
            var root = Resolve(drive);
            if (!new DirectoryInfo(root).FullName.Equals(new DirectoryInfo(root).Root.FullName, StringComparison.OrdinalIgnoreCase))
                throw new PSArgumentException("Use a drive root or specify -Path for a directory.", nameof(Drive));
            roots = [root];
        }
        else roots = [Resolve(Path)];

        var implicitPath = string.Equals(ParameterSetName, "Path", StringComparison.Ordinal)
            && !MyInvocation.BoundParameters.ContainsKey(nameof(Path));
        using var signals = new ScanSignals(_stop);
        CatalogResult result;
        try { result = ScanWithProgress(output, roots, implicitPath); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            if (!Stopping) WriteWarning("Scan canceled. No changes were committed.");
            return;
        }
        if (result.IssueCount > 0)
            WriteWarning($"{result.IssueCount} scan issues. See the Issues table for details.");
        WriteObject(result);
    }

    private CatalogResult ScanWithProgress(string output, string[] roots, bool implicitPath)
    {
        var activity = Refresh ? "SizeCatalog refresh" : "SizeCatalog scan";
        var elapsed = Stopwatch.StartNew();
        var workers = WorkerCount;
        bool refresh = Refresh;
        var token = _stop.Token;
        using var updates = new BlockingCollection<ScanProgress>();
        WriteProgress(new ProgressRecord(1, activity, $"Preparing scan with {workers} workers") { CurrentOperation = output });
        var task = Task.Run(async () =>
        {
            try
            {
                var scan = refresh
                    ? Catalog.RefreshAsync(output, workers, token, implicitPath ? null : roots, updates.Add)
                    : File.Exists(output) && IsEmptyCatalog(output)
                        ? Catalog.PopulateEmptyAsync(roots, output, workers, token, updates.Add)
                        : Catalog.CreateAsync(roots, output, workers, token, updates.Add);
                return await scan.ConfigureAwait(false);
            }
            finally { updates.CompleteAdding(); }
        }, CancellationToken.None);

        try
        {
            // PowerShell requires all stream writes on the pipeline thread.
            ScanProgress last = new("Preparing", 0, 0, 0, 0, output);
            while (!updates.IsCompleted)
            {
                if (updates.TryTake(out var next, 1000)) last = next;
                else if (updates.IsCompleted) break;
                var status = $"{last.Phase} | {last.Files:N0} files | {last.Folders:N0} folders | " +
                    $@"{last.LogicalBytes / 1048576d:N2} MiB | {last.Issues:N0} issues | {elapsed.Elapsed:hh\:mm\:ss}";
                if (token.IsCancellationRequested) status = "Canceling scan and closing database…";
                WriteProgress(new ProgressRecord(1, activity, status) { CurrentOperation = last.Path ?? output });
            }
            return task.GetAwaiter().GetResult();
        }
        finally
        {
            if (!task.IsCompleted)
            {
                _stop.Cancel();
                ((Task)task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
            }
            if (!Stopping) WriteProgress(new ProgressRecord(1, activity, "Finished") { RecordType = ProgressRecordType.Completed });
        }
    }

    protected override void StopProcessing() => _stop.Cancel();
    public void Dispose() => _stop.Dispose();
}
