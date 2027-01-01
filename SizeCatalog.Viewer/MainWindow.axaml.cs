using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Snippets.SizeCatalog;

namespace SizeCatalog.Viewer;

// All continuations access Avalonia controls and must stay on the UI thread.
#pragma warning disable MA0004
public partial class MainWindow : Window
{
    private Inventory? inventory;
    private CancellationTokenSource? operation;
    private List<Row> rows = [];
    private Row? Selected => Tree.SelectedItem as Row;
    private readonly string defaultPath = Path.GetFullPath("SizeCatalog.sqlite");

    public MainWindow() : this(null) { }

    public MainWindow(string? initial)
    {
        InitializeComponent();
        SetupCommands();
        Recover.Click += async (_, _) =>
        {
            if (recoverySource == null) return;
            var output = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Recover to a new catalog",
                SuggestedFileName = Path.GetFileNameWithoutExtension(recoverySource) + ".recovered.sqlite",
                DefaultExtension = "sqlite",
            });
            if (output?.TryGetLocalPath() is { } path) await RecoverCopy(path);
        };
        ReviewMarked.Click += async (_, _) => await ReviewDialog();
        NewScan.Click += async (_, _) => await ShowScanDialog();
        // Open and search are wired alongside their command icons.
        Clear.Click += async (_, _) => { PathFilter.Text = NameFilter.Text = ""; await Search(); };
        All.Click += async (_, _) => await Refresh(null);
        Partial.Click += async (_, _) => { if (Selected is { File: false } row) await Refresh(row); };
        Cancel.Click += (_, _) => RequestCancel();
        Tree.SelectionChanged += (_, _) => UpdateActions();
        Tree.DoubleTapped += async (_, _) => await Toggle();
        Tree.KeyDown += async (_, e) =>
        {
            if (Selected is not { File: false } row) return;
            if (e.Key == Key.Enter || e.Key == (row.Expanded ? Key.Left : Key.Right))
            {
                e.Handled = true;
                await Toggle();
            }
        };
        PathFilter.KeyDown += SearchKey;
        NameFilter.KeyDown += SearchKey;
        if (initial == null && !File.Exists(defaultPath))
        {
            EmptyTitle.Text = "Create an empty catalog here?";
            Hint.Text = "No SizeCatalog.sqlite was found. Creating it will not scan any files.";
            Destination.Text = defaultPath;
            Offer.IsVisible = true;
        }
        else Opened += async (_, _) => await Search(initial ?? defaultPath);
        CreateDefault.Click += async (_, _) => await CreateCatalog();
        OpenOther.Click += async (_, _) => await Browse();
        Dismiss.Click += (_, _) => DismissOffer();
        Closed += (_, _) => operation?.Cancel();
        UpdateActions();
    }

    private void DismissOffer()
    {
        Offer.IsVisible = false;
        EmptyTitle.Text = "Open a SizeCatalog database";
        Hint.Text = "Choose a SQLite file to explore its devices, folders and files.";
    }

    internal Task CreateCatalog() => Run("Creating empty catalog…", async token =>
    {
        await Task.Run(() => Catalog.CreateEmpty(defaultPath, token), token);
        await Load(defaultPath, CancellationToken.None);
    });

    private async Task ShowScanDialog()
    {
        var output = inventory is { IsEmpty: true } ? inventory.Database :
            File.Exists(defaultPath) ? Path.Combine(Path.GetDirectoryName(defaultPath)!,
                $"SizeCatalog-{DateTime.Now:yyyyMMdd-HHmmss}.sqlite") : defaultPath;
        var dialog = new ScanDialog(output, (int)(Workers.Value ?? 4)) { Icon = Icon };
        if (await dialog.ShowDialog<ScanRequest?>(this) is { } request)
            await StartScan(request);
    }

    internal Task StartScan(ScanRequest request) => Run("Scanning filesystem…", async token =>
    {
        var report = BeginScan(token);
        var result = await Task.Run(async () =>
        {
            var roots = request.Roots();
            if (roots.Length == 0) throw new InvalidOperationException("No drives are ready.");
            if (!File.Exists(request.Database)) Catalog.CreateEmpty(request.Database, token);
            return await (request.ReplaceRoots
                ? Catalog.ReplaceRootsAsync(roots, request.Database, request.Workers, token, report)
                : Catalog.PopulateEmptyAsync(roots, request.Database, request.Workers, token, report)).ConfigureAwait(false);
        }, token);
        PathFilter.Text = NameFilter.Text = "";
        Workers.Value = request.Workers;
        string action = request.ReplaceRoots ? "Replaced catalog roots" : "Scanned";
        await Load(request.Database, CancellationToken.None, $"{action}   ·   {result.IssueCount:N0} issues   |   ");
    });

    private async void ArrowClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row }) return;
        e.Handled = true;
        Tree.SelectedItem = row;
        await Toggle();
    }

    private async void SearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await Search();
    }

    private async Task Browse()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open SizeCatalog database",
            FileTypeFilter = [new FilePickerFileType("SQLite") { Patterns = ["*.sqlite", "*.sqlite3", "*.db"] }, FilePickerFileTypes.All],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } file)
        {
            PathFilter.Text = NameFilter.Text = "";
            await Search(file);
        }
    }

    private void UpdateActions()
    {
        bool idle = operation == null;
        RestoreScope.IsEnabled = idle;
        Headers.IsEnabled = idle && inventory != null;
        Offer.IsEnabled = idle;
        Recover.IsVisible = idle && recoverySource != null;
        NewScan.IsEnabled = Open.IsEnabled = Tree.IsEnabled = idle;
        Workers.IsEnabled = idle && inventory is { IsEmpty: false };
        Apply.IsEnabled = Clear.IsEnabled = PathFilter.IsEnabled = NameFilter.IsEnabled =
            All.IsEnabled = idle && inventory is { IsEmpty: false };
        Partial.IsEnabled = idle && Selected is { File: false };
        UpdateMarks();
        Cancel.IsVisible = Progress.IsVisible = !idle;
        Details.Text = Selected is { } row ? $"{row.Kind}    {row.Path}" :
            "Double-click a branch or use ← and → to navigate. Select a folder or device for partial refresh.";
    }

    private bool finishing;
    private ScanProgress? latest;

    /// <summary>Show acknowledgement before invoking cancellation callbacks off the UI thread.</summary>
    private void RequestCancel()
    {
        if (operation is not { IsCancellationRequested: false } active || finishing) return;
        Cancel.IsEnabled = false;
        Cancel.Content = "Cancelling…";
        Status.Text = "Cancelling… Waiting for the current operation to stop.";
        _ = active.CancelAsync();
    }

    /// <summary>Ignore delayed reports from cancelled, committed or superseded operations.</summary>
    internal void ShowProgress(ScanProgress update, CancellationToken token)
    {
        if (operation == null || operation.Token != token || token.IsCancellationRequested || finishing) return;
        latest = update;
        Status.Text = $"{update.Phase}   ·   {update.Files:N0} {(update.Files == 1 ? "file" : "files")}   ·   {update.Folders:N0} {(update.Folders == 1 ? "folder" : "folders")}   ·   {Row.Format(update.LogicalBytes)} logical   ·   {update.Issues:N0} {(update.Issues == 1 ? "issue" : "issues")}";
        CurrentPath.Text = update.Path;
        CurrentPath.IsVisible = !string.IsNullOrEmpty(update.Path);
    }

    private Action<ScanProgress> BeginScan(CancellationToken token)
    {
        Empty.IsVisible = false;
        ShowProgress(new("Preparing", 0, 0, 0, 0, null), token);
        return update => Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowProgress(update, token));
    }

    internal async Task Run(string message, Func<CancellationToken, Task> action)
    {
        if (operation != null) return;
        using var source = new CancellationTokenSource();
        operation = source;
        finishing = false;
        Cancel.IsEnabled = true;
        Cancel.Content = "Cancel";
        lastError = null;
        var previous = Status.Text;
        Status.Text = message;
        UpdateActions();
        try
        {
            await action(source.Token);
            if (string.Equals(Status.Text, message, StringComparison.Ordinal)) Status.Text = previous;
        }
        catch (Exception ex)
        {
            Status.Text = source.IsCancellationRequested ? "Operation canceled." : "Unable to complete operation. " + ex.Message;
            lastError = Status.Text;
        }
        finally
        {
            operation = null;
            latest = null;
            CurrentPath.IsVisible = false;
            Empty.IsVisible = rows.Count == 0;
            UpdateActions();
        }
    }

    internal Task Search(string? file = null)
    {
        file ??= inventory?.Database;
        return file == null ? Task.CompletedTask : Run("Querying catalog…", async token =>
        {
            recoverySource = null;
            try { await Load(file, token); }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteExtendedErrorCode == 776)
            {
                recoverySource = Path.GetFullPath(file);
                Status.Text = $"Interrupted transaction in {recoverySource}. Recover a copy to keep the original intact.";
                lastError = Status.Text;
            }
        });
    }

    private string? recoverySource;

    internal Task RecoverCopy(string destination) => Run("Recovering a copy…", async token =>
    {
        var source = recoverySource ?? throw new InvalidOperationException("Open the interrupted catalog first.");
        var empty = await Task.Run(() => CatalogRecovery.Recover(source, destination, token), token);
        PathFilter.Text = NameFilter.Text = "";
        await Load(destination, CancellationToken.None, empty
            ? "No scan had committed. Created an empty copy.   " : "Recovered the last committed catalog.   ");
    });

    // Once the transaction has committed, cancellation would give a misleading outcome.

    private void ShowSaved()
    {
        if (operation != null)
        {
            finishing = true;
            Cancel.IsEnabled = false;
            Cancel.Content = "Saved";
            Status.Text = "Catalog saved. Loading results…";
            CurrentPath.IsVisible = false;
        }
    }

    private async Task Load(string file, CancellationToken token, string receipt = "")
    {
        if (!token.CanBeCanceled) ShowSaved();
        string path = PathFilter.Text?.Trim() ?? "", name = NameFilter.Text?.Trim() ?? "";
        var result = await Task.Run(() =>
        {
            var data = new Inventory(file, path, name, token);
            var scope = string.Equals(data.Database, inventory?.Database, StringComparison.Ordinal) ? viewScope : null;
            return (data, view: BuildView(data, scope, token));
        }, token);
        token.ThrowIfCancellationRequested();
        Display(result.data, result.view.List, result.view.Scope, receipt);
    }

    private void Display(Inventory data, List<Row> list, Row? scope, string receipt)
    {
        if (!string.Equals(inventory?.Database, data.Database, StringComparison.Ordinal)) marked.Clear();
        review = null;
        recoverySource = null;
        viewScope = scope;
        RestoreScope.IsVisible = scope != null;
        inventory = data;
        Offer.IsVisible = false;
        SourcePath.Text = inventory.Database;
        Title = Path.GetFileName(data.Database) + " • SizeCatalog";
        if (scope != null) receipt += $"View scope  {scope.Path}   |   Catalog totals   ·   ";
        rows = list;
        ApplyMarks();
        Tree.ItemsSource = rows;
        Tree.SelectedIndex = -1;
        if (rows.Count > 0) Tree.ScrollIntoView(0);
        Empty.IsVisible = rows.Count == 0;
        EmptyTitle.Text = inventory.IsEmpty ? "This catalog is empty" : "No matching paths";
        Hint.Text = inventory.IsEmpty ? "Choose New scan to add files and folders." : "Clear the filters or try a different name.";
        Status.Text = $"{receipt}{inventory.Count:N0} {(inventory.Count == 1 ? "file" : "files")}   ·   {inventory.Devices.Length} {(inventory.Devices.Length == 1 ? "device" : "devices")}   ·   Folder sizes include all descendants";
    }

    internal Task Toggle()
    {
        if (Selected is not { File: false } row || inventory == null) return Task.CompletedTask;
        int index = Tree.SelectedIndex;
        return Run("Loading branch…", async token =>
        {
            var updated = new List<Row>(rows);
            if (row.Expanded)
            {
                int end = index + 1;
                while (end < rows.Count && rows[end].Level > row.Level) end++;
                updated.RemoveRange(index + 1, end - index - 1);
            }
            else updated.InsertRange(index + 1, await Task.Run(() => OrderTree(inventory.Children(row, token), sortColumn, descending, token), token));
            updated[index] = row with { Expanded = !row.Expanded };
            rows = updated;
            ApplyMarks();
            Tree.ItemsSource = rows;
            Tree.SelectedIndex = index;
            Tree.ScrollIntoView(index);
            Tree.Focus();
        });
    }

    private async Task Refresh(Row? target)
    {
        if (inventory == null) return;
        var scope = target == null ? "all catalog roots" : target.Device ? "catalog roots on " + target.Path : target.Path;
        var yes = new Button { Content = "Refresh", Classes = { "primary" } };
        var no = new Button { Content = "Cancel" };
        var prompt = new Window
        {
            Icon = Icon, Title = "Refresh catalog", Width = 480, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(24), Spacing = 16,
                Children =
                {
                    new TextBlock { Text = "Rescan " + scope + "?", TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 17 },
                    new TextBlock { Text = "This updates the database from this computer and removes missing records. Filters do not limit the scan. Files on disk are untouched.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children = { yes, no } },
                },
            },
        };
        yes.Click += (_, _) => prompt.Close(true);
        no.Click += (_, _) => prompt.Close(false);
        if (await prompt.ShowDialog<bool>(this)) await Scan(target);
    }

    internal Task Scan(Row? target)
    {
        string db = inventory!.Database;
        int count = (int)(Workers.Value ?? 4);
        return Run("Scanning filesystem and updating catalog…", async token =>
        {
            var report = BeginScan(token);
            var result = await Task.Run(() => target == null
                ? Catalog.RefreshAsync(db, count, token, null, report)
                : Catalog.RefreshFoldersAsync(db, target.Device
                    ? new Inventory(db, "", "", token).Devices.Single(d => string.Equals(d.Path, target.Path, StringComparison.OrdinalIgnoreCase)).Roots!.Select(r => r.Path)
                    : [target.Path], count, token, report), token);
            string receipt = $"Saved   +{result.AddedFiles:N0} added   ·   {result.UpdatedFiles:N0} updated   ·   {result.DeletedFiles:N0} removed   ·   {result.IssueCount:N0} issues   |   ";
            Status.Text = receipt;
            await Load(db, CancellationToken.None, receipt);
        });
    }
}
