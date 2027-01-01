using Avalonia.Threading;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;
using Snippets.SizeCatalog;

namespace SizeCatalog.Viewer;

public partial class MainWindow
{
    internal sealed class AgentTools(MainWindow view)
    {
        private string? reviewed;

        private static object Describe(Row r) => new
        {
            gitStatus = r.Git.State, gitDetail = r.Git.Tip, r.Kind, r.Path, r.Level, r.Expanded, r.Marked, logicalBytes = r.Logical, physicalBytes = r.Physical,
            r.Owner, r.Modified, r.Attributes,
        };

        private object State() => new
        {
            recoverySource = view.recoverySource, database = view.inventory?.Database, view.defaultPath, empty = view.inventory?.IsEmpty,
            busy = view.operation != null, progress = view.latest, cancelling = view.operation?.IsCancellationRequested == true, status = view.Status.Text, error = view.lastError,
            scope = view.viewScope?.Path, scopeKind = view.viewScope?.Kind,
            view.sortColumn, view.descending, deletionFailures = view.lastDeletionFailures,
            workers = view.Workers.Value, pathFilter = view.PathFilter.Text, filename = view.NameFilter.Text,
            files = view.inventory?.Count, visibleRows = view.rows.Count, marked = view.marked.Count,
            selected = view.Selected?.Path, offer = view.Offer.IsVisible,
        };

        private static Task<string> Ui(Func<Task<object>> work) => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try { return JsonSerializer.Serialize(await work().ConfigureAwait(true), JsonSerializerOptions.Web); }
            catch (Exception ex) { throw new McpException(ex.Message, ex); }
        });

        private void Idle()
        {
            if (view.operation != null) throw new InvalidOperationException("Busy. Check status or cancel.");
            if (!view.IsEnabled || view.OwnedWindows.Count != 0) throw new InvalidOperationException("Close the current modal dialog first.");
        }

        private Task<string> Action(Func<Task> action, bool background = false) => Ui(async () =>
        {
            Idle();
            view.lastError = null;
            var pending = action();
            if (!background || pending.IsCompleted) await pending.ConfigureAwait(true);
            if (view.lastError != null) throw new InvalidOperationException(view.lastError);
            return State();
        });

        private Row Find(string path, string? kind = null) => view.rows.SingleOrDefault(r =>
            string.Equals(path, r.Path, StringComparison.Ordinal) &&
            (kind == null || string.Equals(kind, r.Kind, StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidOperationException("No matching visible row. Expand its parent or clear filters.");

        private void Select(Row row)
        {
            view.Tree.SelectedItem = row;
            view.Tree.ScrollIntoView(view.rows.IndexOf(row));
        }

        [McpServerTool(Name = "viewer_status"), Description("Current catalog, filters, selection, worker count and operation outcome. Poll until busy=false after background work.")]
        public Task<string> Status() => Ui(() => Task.FromResult(State()));

        [McpServerTool(Name = "recover_copy"), Description("Recover the interrupted catalog identified by viewer_status to a new file. Never replaces the original.")]
        public Task<string> Recover(string destination) => Action(() => view.RecoverCopy(destination));

        [McpServerTool(Name = "list_drives"), Description("List mounted drives and roots used for a system scan on the viewer host.")]
        public string Drives() => JsonSerializer.Serialize(new
        {
            drives = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.RootDirectory.FullName),
            systemRoots = Catalog.SystemRoots(),
        });

        [McpServerTool(Name = "open_catalog"), Description("Open an existing SQLite catalog. Omit database for the default. Clears filters.")]
        public Task<string> Open(string? database = null) => Action(() =>
        {
            view.PathFilter.Text = view.NameFilter.Text = "";
            return view.Search(database ?? view.defaultPath);
        });

        [McpServerTool(Name = "create_empty_catalog"), Description("Create and open a new empty catalog, without scanning or overwriting. Defaults to SizeCatalog.sqlite in the launch directory.")]
        public Task<string> Create(string? database = null) => Action(() =>
        {
            var path = Path.GetFullPath(database ?? view.defaultPath);
            return view.Run("Creating empty catalog…", async token =>
            {
                await Task.Run(() => Catalog.CreateEmpty(path, token), token).ConfigureAwait(true);
                view.PathFilter.Text = view.NameFilter.Text = "";
                await view.Load(path, token).ConfigureAwait(true);
            });
        });

        [McpServerTool(Name = "search"), Description("Apply combined case-insensitive folder path and filename filters. Supports * and ?. Omit both to clear.")]
        public Task<string> Search(string path = "", string filename = "") => Action(() =>
        {
            if (view.inventory == null) throw new InvalidOperationException("Open a catalog first.");
            view.PathFilter.Text = path;
            view.NameFilter.Text = filename;
            return view.Search();
        });

        [McpServerTool(Name = "set_view_scope"), Description("Show only this visible device or folder and its descendants. Specify kind Device or Folder for ambiguous paths.")]
        public Task<string> Scope(string path, string? kind = null) => Action(() => view.ChangeScope(Find(path, kind)));

        [McpServerTool(Name = "restore_view_scope"), Description("Return to the complete device tree, preserving filters and sorting.")]
        public Task<string> Restore() => Action(() => view.ChangeScope(null));

        [McpServerTool(Name = "show_properties"), Description("Open the native Properties dialog for a visible row on the Windows viewer desktop. Specify kind for ambiguous paths.")]
        public Task<string> Properties(string path, string? kind = null) => Ui(() =>
        {
            Idle();
            var row = Find(path, kind);
            view.InvokeWindowsProperties(row.Path);
            return Task.FromResult<object>(new { path = row.Path, opened = true });
        });

        [McpServerTool(Name = "sort_rows"), Description("Sort siblings by Name, Logical, Physical, Owner, Modified or Attributes. Set descending for reverse order.")]
        public Task<string> Sort(string column, bool descending = false) => Action(() => view.SortRows(column, descending));

        [McpServerTool(Name = "list_rows"), Description("Page through visible tree rows or all marked rows, including hidden marks. Limit 1–500.")]
        public Task<string> Rows(int offset = 0, int limit = 100, bool markedOnly = false) => Ui(() =>
        {
            if (offset < 0 || limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
            IEnumerable<Row> source = markedOnly ? view.marked.Values : view.rows;
            return Task.FromResult<object>(source.Skip(offset).Take(limit).Select(Describe).ToArray());
        });

        [McpServerTool(Name = "navigate"), Description("Select a visible path and optionally expand or collapse it. For ambiguous paths specify kind Device, Folder or File.")]
        public Task<string> Navigate(string path, string? kind = null, bool? expanded = null) => Action(() =>
        {
            var row = Find(path, kind);
            Select(row);
            return expanded != null && !row.File && row.Expanded != expanded ? view.Toggle() : Task.CompletedTask;
        });

        private void SetWorkers(int count)
        {
            if (count is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(count));
            view.Workers.Value = count;
        }

        [McpServerTool(Name = "new_scan"), Description("Start a background scan. Set replaceRoots=true and specify a database to replace its saved roots and scan results. Scope folder or drive requires a host path. Scope system scans all local roots. Poll viewer_status.")]
        public Task<string> Scan(string scope, string? path = null, string? database = null, int workers = 4,
            bool replaceRoots = false) => Action(() =>
        {
            if (replaceRoots && string.IsNullOrWhiteSpace(database))
                throw new ArgumentException("Specify the catalog to replace.", nameof(database));
            SetWorkers(workers);
            var db = Path.GetFullPath(database ?? view.inventory?.Database ?? view.defaultPath);
            if (Directory.Exists(db)) db = Path.Combine(db, "SizeCatalog.sqlite");
            var request = scope switch
            {
                "folder" when !string.IsNullOrWhiteSpace(path) => new ScanRequest(db, workers, Folder: path),
                "drive" when DriveInfo.GetDrives().Any(d => string.Equals(d.RootDirectory.FullName, path, StringComparison.Ordinal)) =>
                    new ScanRequest(db, workers, Drive: path),
                "system" when path == null => new ScanRequest(db, workers),
                _ => throw new ArgumentException("Use folder with path, drive with exact root, or system without path.", nameof(scope)),
            };
            return view.StartScan(request with { ReplaceRoots = replaceRoots });
        }, true);

        [McpServerTool(Name = "refresh"), Description("Rescan all original roots (scope all), or a visible device or folder (scope device/folder and exact path). Removes missing catalog records. Poll viewer_status.")]
        public Task<string> Refresh(string scope, string? path = null, int workers = 4) => Action(() =>
        {
            if (view.inventory is not { IsEmpty: false }) throw new InvalidOperationException("Open a populated catalog.");
            SetWorkers(workers);
            return scope switch
            {
                "all" when path == null => view.Scan(null),
                "device" or "folder" when path != null => view.Scan(Find(path, scope)),
                _ => throw new ArgumentException("Specify all, device or folder.", nameof(scope)),
            };
        }, true);

        [McpServerTool(Name = "cancel_operation"), Description("Request cancellation of the current viewer operation. Already deleted files cannot be recovered.")]
        public Task<string> Cancel() => Ui(() =>
        {
            view.RequestCancel();
            return Task.FromResult(State());
        });

        [McpServerTool(Name = "mark_rows"), Description("Mark exact visible file/folder paths for review. Set marked=false to unmark, including hidden marks. No filesystem changes.")]
        public Task<string> Mark(string[] paths, bool marked = true) => Action(() =>
        {
            try
            {
                foreach (var path in paths)
                {
                    if (!marked && !view.marked.ContainsKey(path)) continue;
                    view.SetMark(marked ? Find(path) : view.marked[path], marked);
                }
            }
            finally { view.Rebind(); }
            return Task.CompletedTask;
        });

        [McpServerTool(Name = "review_marked"), Description("Review all marked paths, sizes and blockers. Set skipBlocked=true for a new review limited to eligible items. Inspect the exclusions before confirming.")]
        public Task<string> Review(bool skipBlocked = false) => Ui(async () =>
        {
            Idle();
            await view.PreviewBatch(skipBlocked).ConfigureAwait(true);
            var batch = view.review ?? throw new InvalidOperationException(view.lastError);
            reviewed = batch.CanDelete ? batch.Token : null;
            return new { token = reviewed, batch.Expires, batch.CanDelete, batch.SkipBlocked, batch.Files, batch.Folders,
                batch.Bytes, batch.PhysicalBytes, batch.Blocked, batch.Retained, paths = batch.Targets.Select(r => r.Path),
                marked = batch.Targets.Select(Describe), eligible = skipBlocked ? batch.Eligible : null };
        });

        [McpServerTool(Name = "delete_marked", Destructive = true), Description("Permanently delete the reviewed set. Requires authorization, a current token and DELETE MARKED or DELETE ELIGIBLE for a skipBlocked review. No recycle bin.")]
        public Task<string> Delete(string token, string confirmation) => Action(() =>
        {
            if (reviewed == null || !string.Equals(confirmation, view.review?.SkipBlocked == true ? "DELETE ELIGIBLE" : "DELETE MARKED", StringComparison.Ordinal)
                || !string.Equals(token, reviewed, StringComparison.Ordinal))
                throw new InvalidOperationException("Review and explicitly confirm deletion.");
            reviewed = null;
            return view.DeleteBatch(token);
        });
    }
}
