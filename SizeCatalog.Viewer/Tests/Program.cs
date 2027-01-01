using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SizeCatalog.Viewer;
using Snippets.SizeCatalog;

namespace Viewer.Tests;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        if (Environment.GetEnvironmentVariable("SIZECATALOG_MOCK_ONLY") is "1")
        {
            CheckScopeAndGitFixtures();
            VerifyPropertiesFixture();
            return;
        }
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var task = Dispatcher.UIThread.InvokeAsync(Test);
        while (!task.IsCompleted)
        {
            limit.Token.ThrowIfCancellationRequested();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task Test()
    {
        var dir = Directory.CreateTempSubdirectory("CatalogViewer-").FullName;
        var root = Directory.CreateDirectory(Path.Combine(dir, "Documents")).FullName;
        var alpha = Directory.CreateDirectory(Path.Combine(root, "Alpha")).FullName;
        var beta = Directory.CreateDirectory(Path.Combine(root, "Beta")).FullName;
        var db = Path.Combine(dir, "inventory.sqlite");
        string a = Path.Combine(alpha, "Annual report.pdf"), b = Path.Combine(beta, "Other.pdf");
        File.WriteAllBytes(a, new byte[10000]);
        File.WriteAllBytes(b, new byte[20000]);
        File.WriteAllBytes(Path.Combine(alpha, "Notes.txt"), new byte[50]);
        var previous = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = dir;
            await VerifyWindow(dir, root, db, a, b).ConfigureAwait(true);
            if (Environment.GetEnvironmentVariable("SC_REVIEW_DB") is { } live) await VerifyDenied(live, dir).ConfigureAwait(true);
            await VerifySubset(dir).ConfigureAwait(true);
            await VerifyRecheck(dir).ConfigureAwait(true);
            await VerifyRepositories(dir).ConfigureAwait(true);
            await VerifyScanBoundaries(dir).ConfigureAwait(true);
            await VerifyReplaceScan(dir).ConfigureAwait(true);
            await VerifyCanceledDeletion(dir).ConfigureAwait(true);
        }
        finally { Environment.CurrentDirectory = previous; }
        CheckScopeAndGitFixtures();
        CheckBlockerFixture();
        CheckSubsetFixture();
        VerifyMixedSiblings(null);
        VerifyMixedSiblings((rows, column, desc) => MainWindow.OrderTree(rows, column, desc, CancellationToken.None));
        VerifyOrdering(null);
        VerifyOrdering((rows, column, desc) => MainWindow.OrderTree(rows, column, desc, CancellationToken.None));
        await VerifyStartup(dir).ConfigureAwait(true);
    }

    private static void Git(string directory, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit();
        Check(process.ExitCode == 0, "Git fixture setup failed");
    }

    private static async Task VerifyRepositories(string dir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dir, "Git fixtures")).FullName;
        var clean = Directory.CreateDirectory(Path.Combine(root, "Clean")).FullName;
        var parent = Directory.CreateDirectory(Path.Combine(root, "Outer")).FullName;
        var unknown = Directory.CreateDirectory(Path.Combine(root, "Unknown")).FullName;
        var nested = Path.Combine(parent, "ignored", "nested");
        Git(clean, "init", "-q");
        Git(parent, "init", "-q");
        File.AppendAllText(Path.Combine(parent, ".git", "info", "exclude"), "\n/ignored/\n");
        Git(parent, "worktree", "add", "--orphan", "-b", "nested", nested);
        File.WriteAllText(Path.Combine(nested, "change.txt"), "new");
        File.WriteAllText(Path.Combine(unknown, ".git"), "invalid");
        var db = Path.Combine(dir, "git.sqlite");
        await Catalog.CreateAsync([root], db).ConfigureAwait(true);
        File.WriteAllText(Path.Combine(clean, "later.txt"), "Created after scan");
        Inventory Snapshot() => new(db, "", "", CancellationToken.None);
        var saved = Snapshot();
        VerifyGitStates(new[] { root, clean, nested, parent, unknown }.Select(path =>
            saved.FindScope(path)!.Git.State).ToArray());
        var window = new MainWindow();
        window.Show();
        await window.Search(db).ConfigureAwait(true);
        var tree = window.FindControl<ListBox>("Tree")!;
        var badges = tree.Items.Cast<Row>().Where(r => r.Level == 2).Select(r => r.Git).ToArray();
        Check(badges.Length == 3 && badges[0].State is "Clean" && badges[1].State is "Dirty" && badges[2].State is "Unknown", "Bound Git statuses");
        window.CaptureRenderedFrame()!.Save(Path.Combine(dir, "git.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Check(window.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text is "\U000F02A2" && text.IsVisible) == 3, "Visible Git icons");
        window.Close();
        await Catalog.RefreshFoldersAsync(db, [clean]).ConfigureAwait(true);
        var refreshed = Snapshot();
        Check(refreshed.FindScope(clean)!.Git.State is "Dirty" && refreshed.FindScope(parent)!.Git.State is "Dirty",
            "Partial refresh must update the selected repository and preserve unrelated status");
        File.AppendAllText(Path.Combine(parent, ".git", "info", "exclude"), "\n/change.txt\n");
        await Catalog.RefreshFoldersAsync(db, [nested]).ConfigureAwait(true);
        refreshed = Snapshot();
        Check(refreshed.FindScope(nested)!.Git.State is "Clean" && refreshed.FindScope(parent)!.Git.State is "Clean",
            "Refreshing a linked worktree must clear the parent's aggregate when the last dirty child becomes clean");
        if (OperatingSystem.IsWindows())
            await VerifyWindowsGitAliases(db, clean, nested).ConfigureAwait(true);
        Console.WriteLine("PASS persisted Git icons, scan snapshot, partial refresh, linked worktree propagation and invalid marker");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task VerifyWindowsGitAliases(string db, string clean, string nested)
    {
        Inventory Snapshot() => new(db, "", "", CancellationToken.None);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False");
        connection.Open();
        using var change = connection.CreateCommand();
        change.CommandText = "UPDATE GitRoots SET Path=$alias WHERE Path=$path";
        change.Parameters.AddWithValue("$alias", clean.ToUpperInvariant());
        change.Parameters.AddWithValue("$path", clean);
        Check(change.ExecuteNonQuery() == 1, "Windows Git alias fixture");
        Check(Snapshot().FindScope(clean)!.Git.State is "Dirty", "Windows Git badge matches the catalog folder across casing");
        await Catalog.RefreshFoldersAsync(db, [nested]).ConfigureAwait(true);
        Check(Snapshot().FindScope(clean)!.Git.State is "Dirty", "Unrelated refresh preserves Windows Git aliases");
        await Catalog.RefreshFoldersAsync(db, [clean]).ConfigureAwait(true);
        change.CommandText = "SELECT count(*) FROM GitRoots WHERE Path=$path OR Path=$alias";
        Check(Convert.ToInt64(change.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1,
            "Windows refresh reconciles the Git alias without leaving a duplicate");
    }

    /// <summary>TR-SIZECATALOG-SCAN-001 and TR-SIZECATALOG-VIEW-001 regression checks for review findings.</summary>
    private static async Task VerifyScanBoundaries(string dir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dir, "scan-boundaries")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(dir, "external-target")).FullName;
        var matches = Directory.CreateDirectory(Path.Combine(root, "Évidence")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(matches, "Empty matching folder"));
        var included = Path.Combine(matches, "File_100%.txt");
        File.WriteAllText(included, "physical allocation");
        File.WriteAllText(Path.Combine(root, "File_100%.txt"), "outside matching folders");
        File.WriteAllText(Path.Combine(matches, "FileX100Y.txt"), "");
        File.WriteAllText(Path.Combine(target, "outside.txt"), "must never be scanned");
        var link = Path.Combine(root, "DirectoryLink");
        if (OperatingSystem.IsWindows())
        {
            var junction = new System.Diagnostics.ProcessStartInfo("cmd.exe")
                { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "/d", "/c", "mklink", "/J", link, target })
                junction.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(junction)!;
            await process.WaitForExitAsync().ConfigureAwait(true);
            Check(process.ExitCode == 0, "Junction fixture creation");
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        var db = Path.Combine(dir, "boundaries.sqlite");
        var result = await Catalog.CreateAsync([root], db).ConfigureAwait(true);
        Check(result.FileCount == 3 && result.IssueCount == 1, "Reparse point is reported and its contents are skipped");
        try
        {
            await Catalog.CreateAsync([link], Path.Combine(dir, "linked.sqlite")).ConfigureAwait(true);
            throw new InvalidOperationException("Explicit reparse root was accepted");
        }
        catch (IOException ex) when (ex.Message.Contains("directory reparse point", StringComparison.Ordinal)) { }

        var query = new Inventory(db, "*évidence*", "file_100%", CancellationToken.None);
        var folder = query.FindScope(matches)!;
        var matched = query.Children(folder, CancellationToken.None);
        Check(query.Count == 1 && matched.Count == 1 && string.Equals(matched[0].Path, included, StringComparison.Ordinal),
            "SQL filters preserve case-insensitive Unicode wildcard and literal percent/underscore matching");
        if (OperatingSystem.IsLinux())
            Check(matched[0].Physical is long bytes && bytes > 0 && bytes % 512 == 0, "statx reports real allocated bytes");
        var foldersOnly = new Inventory(db, "empty matching", "", CancellationToken.None);
        Check(foldersOnly.Count == 0 && foldersOnly.Children(folder, CancellationToken.None).Count == 1,
            "Folder-only filters preserve empty matches and their ancestors");
        Console.WriteLine("PASS skipped directory reparse point, rejected reparse root, allocation, and SQLite filter semantics");
    }

    private static void CheckScopeAndGitFixtures()
    {
        VerifyScopeContract(["Alpha", "Annual report.pdf", "Notes.txt"], true, true, true);
        foreach (var invalid in new[] { 0, 1, 2, 3 })
        {
            try { VerifyScopeContract(invalid == 0 ? ["drive", "Alpha"] : ["Alpha", "Annual report.pdf", "Notes.txt"], invalid != 1, invalid != 2, invalid != 3); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Bad scope accepted");
        }
        Console.WriteLine("PASS scope fixture and four negative controls");
        VerifyGitStates(["None", "Clean", "Dirty", "Dirty", "Unknown"]);
        foreach (int i in Enumerable.Range(0, 5))
        {
            string[] bad = ["None", "Clean", "Dirty", "Dirty", "Unknown"];
            bad[i] = "Checking";
            try { VerifyGitStates(bad); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Missing Git state accepted");
        }
        Console.WriteLine("PASS Git state fixture and five negative controls");
    }

    // 2027-01-01. Each case pins the complete visible preorder, including descendants.
    // 2027-01-01. Identical keys across columns isolate host-specific grouping from direction.
    private static void VerifyMixedSiblings(Func<List<Row>, string, bool, List<Row>>? sort)
    {
        static Row Entry(string key, int size, bool file) => new(size, key, 2, size, size, key, key, key, File: file);
        var a = Entry("A", 1, true);
        var b = Entry("B", 2, false);
        var c = Entry("C", 3, false);
        var d = Entry("D", 4, true);
        var child = Entry("B/child", 9, true) with { Level = 3 };
        foreach (var column in new[] { "Name", "Logical", "Physical", "Owner", "Modified", "Attributes" })
        foreach (bool desc in new[] { false, true })
        {
            Row[] grouped = desc ? [c, b, child, d, a] : [b, child, c, a, d];
            Row[] mixed = desc ? [d, c, b, child, a] : [a, b, child, c, d];
            var expected = OperatingSystem.IsWindows() ? grouped : mixed;
            var wrong = OperatingSystem.IsWindows() ? mixed : grouped;
            var actual = sort == null ? expected.ToList() : sort([d, b, child, a, c], column, desc);
            Check(actual.SequenceEqual(expected) && !actual.SequenceEqual(wrong), $"Sibling grouping {column} descending={desc}");
        }
        Console.WriteLine($"PASS 12 mixed-sibling cases and 12 controls, folders first={OperatingSystem.IsWindows()}, fixture={sort == null}");
    }

    private static void VerifyOrdering(Func<List<Row>, string, bool, List<Row>>? sort)
    {
        Row root = new(0, "/", 0, 30, null, "", "", "");
        Row a = new(1, "Alpha", 1, 20, 2, "beta", "2026-01-02T00:00:09", "Archive");
        Row b = new(2, "beta", 1, 10, 10, "Alpha", "2026-01-02T00:00:01", "Hidden");
        Row child = new(3, "Alpha/Z", 2, 20, 2, "", "", "", File: true) { Marked = true };
        Row unknown = new(4, "Gamma", 1, 100, null, "zzz", "2026-03", "Normal");
        foreach (var column in new[] { "Name", "Logical", "Physical", "Owner", "Modified", "Attributes" })
        foreach (bool desc in new[] { false, true })
        {
            bool reverse = (column is "Logical" or "Owner" or "Modified") ^ desc;
            List<Row> expected = reverse ? [root, b, a, child] : [root, a, child, b];
            if (column is "Physical") expected.Add(unknown);
            List<Row> input = [root, a, child, b];
            if (column is "Physical") input.Insert(1, unknown);
            var actual = sort == null ? expected.ToList() : sort(input, column, desc);
            bool Matches(List<Row> result) => expected.SequenceEqual(result, ReferenceEqualityComparer.Instance);
            Check(Matches(actual) && !Matches([root, a, b, child]) && !Matches([.. actual.AsEnumerable().Reverse()]), column);
        }
        Console.WriteLine("PASS 12 sort cases and 24 negative controls " + (sort == null ? "fixture" : "viewer"));
    }

    private static async Task VerifyFeedback(MainWindow window)
    {
        var cancel = window.FindControl<Button>("Cancel")!;
        var status = window.FindControl<TextBlock>("Status")!;
        var path = window.FindControl<TextBlock>("CurrentPath")!;
        string? text = null, current = null, stopping = null, late = null;
        bool enabled = true, ready = false;
        await window.Run("Starting", async token =>
        {
            window.ShowProgress(new("Scanning", 12, 3, 512, 2, "Documents"), token);
            text = status.Text;
            current = path.Text;
            cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            stopping = status.Text;
            enabled = cancel.IsEnabled;
            Check(token.IsCancellationRequested && cancel.Content is "Cancelling…" && !enabled, "Cancel acknowledgement");
            window.ShowProgress(new("Saving", 16, 4, 768, 3, null), token);
            late = status.Text;
            await Task.Yield();
            token.ThrowIfCancellationRequested();
        }).ConfigureAwait(true);
        Check(!cancel.IsVisible && status.Text is "Operation canceled." && string.Equals(stopping, late, StringComparison.Ordinal), "Cancel settlement");
        await window.Run("Next", _ =>
        {
            ready = cancel.IsEnabled && cancel.Content is "Cancel";
            return Task.CompletedTask;
        }).ConfigureAwait(true);
        Check(ready, "Cancel reset");
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { Status = text, Path = current, Stopping = stopping, Enabled = enabled, Late = late, Ready = ready }));
    }

    private static async Task VerifyRecovery(MainWindow skipped, string dir)
    {
        if (Environment.GetEnvironmentVariable("SIZECATALOG_REPRO") is { } interrupted)
        {
            await skipped.Search(interrupted).ConfigureAwait(true);
            Check(skipped.FindControl<Button>("Recover")!.IsVisible, skipped.FindControl<TextBlock>("Status")!.Text!);
            var copy = Path.Combine(dir, "Recovered.sqlite");
            await skipped.RecoverCopy(copy).ConfigureAwait(true);
            Check(!skipped.FindControl<Button>("Recover")!.IsVisible, skipped.FindControl<TextBlock>("Status")!.Text!);
            VerifyEmpty(copy);
            Console.WriteLine("PASS SQLite rollback recovery on isolated copy");
        }
    }

    private static async Task VerifyStartup(string dir)
    {
        var old = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = dir;
            var db = Path.Combine(dir, "SizeCatalog.sqlite");
            var explicitFile = new MainWindow("missing.sqlite");
            Check(!explicitFile.FindControl<StackPanel>("Offer")!.IsVisible, "Explicit path must bypass offer");
            var skipped = new MainWindow();
            skipped.Show();
            VerifyButtonStates(skipped, dir);
            await VerifyFeedback(skipped).ConfigureAwait(true);
            Check(skipped.FindControl<StackPanel>("Offer")!.IsVisible && !File.Exists(db), "Missing catalog prompt");
            skipped.CaptureRenderedFrame()!.Save(Path.Combine(dir, "offer.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            skipped.FindControl<Button>("Dismiss")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(!skipped.FindControl<StackPanel>("Offer")!.IsVisible && !File.Exists(db), "Cancel");
            await VerifyRecovery(skipped, dir).ConfigureAwait(true);
            skipped.Close();
            var window = new MainWindow();
            window.Show();
            var competing = new MainWindow();
            await window.CreateCatalog().ConfigureAwait(true);
            Check(File.Exists(db) && window.FindControl<ListBox>("Tree")!.ItemCount == 0, window.FindControl<TextBlock>("Status")!.Text!);
            Check(!window.FindControl<StackPanel>("Offer")!.IsVisible, "Dismiss after creation");
            VerifyEmpty(db);
            var bytes = File.ReadAllBytes(db);
            await competing.CreateCatalog().ConfigureAwait(true);
            Check(bytes.SequenceEqual(File.ReadAllBytes(db)), "Overwrote new catalog");
            window.Close();
            var existing = new MainWindow();
            existing.Show();
            for (int i = 0; i < 200 && !existing.FindControl<Button>("NewScan")!.IsEnabled; i++)
                await Task.Delay(10).ConfigureAwait(true);
            Check(!existing.FindControl<StackPanel>("Offer")!.IsVisible && existing.FindControl<ListBox>("Tree")!.ItemCount == 0 && existing.Title!.Contains("SizeCatalog.sqlite", StringComparison.Ordinal), "Automatic open");
            await VerifyDialog(existing, dir, db).ConfigureAwait(true);
            existing.Close();
            Console.WriteLine("PASS offer, cancel, explicit path, creation, no overwrite, automatic reopen");
        }
        finally { Environment.CurrentDirectory = old; }
    }

    private static void VerifyButtonStates(MainWindow window, string dir)
    {
        window.CaptureRenderedFrame()?.Dispose();
        var open = window.FindControl<Button>("Open")!;
        var point = open.TranslatePoint(new Point(10, 10), window)!.Value;
        window.MouseMove(point);
        window.CaptureRenderedFrame()!.Save(Path.Combine(dir, "hover.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        static void Colors(Button button, string background, string foreground)
        {
            var presenter = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                .First(p => p.Name is "PART_ContentPresenter");
            Check(presenter.Background is Avalonia.Media.ISolidColorBrush bg && bg.Color == Avalonia.Media.Color.Parse(background)
                && presenter.Foreground is Avalonia.Media.ISolidColorBrush fg && fg.Color == Avalonia.Media.Color.Parse(foreground),
                $"{button.Name}: {presenter.Background} / {presenter.Foreground}");
        }
        Colors(open, "#BCE6F8", "#102C42");
        Colors(window.FindControl<Button>("All")!, "#EDEDED", "#595959");
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        Colors(open, "#9BC9E2", "#0C2236");
        window.MouseMove(new Point(1, 1));
        window.MouseUp(new Point(1, 1), Avalonia.Input.MouseButton.Left);
        var scan = window.FindControl<Button>("NewScan")!;
        window.MouseMove(scan.TranslatePoint(new Point(10, 10), window)!.Value);
        Colors(scan, "#005B55", "White");
        Console.WriteLine("PASS rendered toolbar hover, press, disabled and primary colors");
    }

    private static void VerifyEmpty(string db)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var sql = connection.CreateCommand();
        sql.CommandText = "SELECT (SELECT count(*) FROM Files)+(SELECT count(*) FROM Folders)+(SELECT count(*) FROM Issues)";
        Check((long)sql.ExecuteScalar()! == 0, "Expected zero files, folders and issues");
        sql.CommandText = "PRAGMA integrity_check";
        Check(string.Equals((string?)sql.ExecuteScalar(), "ok", StringComparison.Ordinal), "SQLite integrity");
        Console.WriteLine("PASS empty schema and integrity in a nonempty directory");
    }

    /// <summary>FR-SIZECATALOG-VIEW-001 / ac-view-fr. A selected catalog keeps its path and receives the new roots.</summary>
    private static async Task VerifyReplaceScan(string dir)
    {
        string oldRoot = Directory.CreateDirectory(Path.Combine(dir, "old-scan-root")).FullName;
        string newRoot = Directory.CreateDirectory(Path.Combine(dir, "new-scan-root")).FullName;
        string oldFile = Path.Combine(oldRoot, "old.txt");
        File.WriteAllText(oldFile, "old inventory");
        File.WriteAllText(Path.Combine(newRoot, "new.txt"), "replacement inventory");
        string db = Path.Combine(dir, "replace.sqlite");
        await Catalog.CreateAsync([oldRoot], db).ConfigureAwait(true);

        using var cancel = new CancellationTokenSource();
        try
        {
            await Catalog.ReplaceRootsAsync([newRoot], db, cancellationToken: cancel.Token,
                progress: update => { if (update.Phase is "Saving catalog") cancel.Cancel(); }).ConfigureAwait(true);
            throw new InvalidOperationException("Canceled replacement was committed");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }

        Inventory Snapshot() => new(db, "", "", CancellationToken.None);
        Check(Snapshot().FindScope(oldRoot) != null && Snapshot().FindScope(newRoot) == null,
            "Cancellation immediately before commit must preserve the old catalog");

        var window = new MainWindow();
        window.Show();
        var dialog = new ScanDialog(Path.Combine(dir, "suggested-new.sqlite"), 2);
        var response = dialog.ShowDialog<ScanRequest?>(window);
        dialog.FindControl<TextBox>("Root")!.Text = newRoot;
        dialog.FindControl<TextBox>("Output")!.Text = db;
        dialog.FindControl<Button>("Start")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var request = await response.ConfigureAwait(true) ?? throw new InvalidOperationException("No selected destination");
        Check(request.ReplaceRoots && string.Equals(request.Database, db, StringComparison.Ordinal), "Picked file must enable root replacement");
        await window.StartScan(request).ConfigureAwait(true);
        var saved = Snapshot();
        Check(saved.Count == 1 && saved.FindScope(oldRoot) == null && saved.FindScope(newRoot) != null && File.Exists(oldFile),
            "The selected catalog must contain only the new root and preserve the original file");
        window.Close();
        Console.WriteLine("PASS selected catalog replaces roots in place and cancellation rolls back");
    }

    private static async Task VerifyDialog(MainWindow window, string dir, string db)
    {
        Check(window.Icon != null, "No app icon");
        var dialog = new ScanDialog(db, 8) { Icon = window.Icon };
        var response = dialog.ShowDialog<ScanRequest?>(window);
        dialog.FindControl<TextBox>("Root")!.Text = Path.Combine(dir, "Documents");
        dialog.CaptureRenderedFrame()!.Save(Path.Combine(dir, "scan.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        dialog.FindControl<RadioButton>("Drive")!.IsChecked = true;
        Check(dialog.Request().Drive != null && dialog.Request().Roots().Length == 1, "Drive scope");
        dialog.FindControl<RadioButton>("SystemScope")!.IsChecked = true;
        Check(dialog.Request().Roots().SequenceEqual(Catalog.SystemRoots()), "System scope");
        dialog.FindControl<RadioButton>("Folder")!.IsChecked = true;
        dialog.FindControl<Button>("Start")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var request = await response.ConfigureAwait(true) ?? throw new InvalidOperationException("No request");
        Check(request.Workers == 8 && request.Folder != null, "Folder scope and worker count");
        VerifyEmpty(db);
        var updates = new List<string>();
        var status = window.FindControl<TextBlock>("Status")!;
        status.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty) updates.Add(status.Text ?? "");
        };
        await window.StartScan(request).ConfigureAwait(true);
        Check(updates.Any(value => value.Contains("3 files", StringComparison.Ordinal) && value.Contains("3 folders", StringComparison.Ordinal)), string.Join(" / ", updates));
        Console.WriteLine("PASS live scanner " + string.Join(" / ", updates));
        Check(window.FindControl<ListBox>("Tree")!.ItemCount == 4, window.FindControl<TextBlock>("Status")!.Text!);
        var before = File.ReadAllBytes(db);
        await window.StartScan(request).ConfigureAwait(true);
        Check(before.SequenceEqual(File.ReadAllBytes(db)) && window.FindControl<TextBlock>("Status")!.Text!.Contains("already contains", StringComparison.Ordinal), "Nonempty destination");
        await window.StartScan(request with { Database = Path.Combine(dir, "other.sqlite") }).ConfigureAwait(true);
        Check(window.Title!.Contains("other.sqlite", StringComparison.Ordinal), "New destination");
        Console.WriteLine("PASS icon, scan dialog, drive and system selection, folder scan, destination, nonempty protection");
    }

    private static async Task VerifyHeaders(MainWindow window, ListBox tree, string dir)
    {
        async Task Click(string key)
        {
            var button = window.FindControl<Button>("Sort" + key)!;
            Check(button.IsEffectivelyEnabled, "Disabled header " + key);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            while (!button.IsEffectivelyEnabled) await Task.Delay(5).ConfigureAwait(true);
        }
        Row[] Visible() => tree.Items.Cast<Row>().ToArray();
        var file = Visible()[3];
        tree.SelectedItem = file;
        window.SetMark(file, true);
        await Click("Logical").ConfigureAwait(true);
        Check(Visible()[3].Name is "Notes.txt" && Visible()[4].Marked, "Ascending size and mark");
        await Click("Logical").ConfigureAwait(true);
        Check(Visible() is [_, _, { Name: "Beta" }, { Name: "Alpha", Expanded: true }, { Marked: true }, _]
            && ReferenceEquals(tree.SelectedItem, file), "Descending branch, mark and selection");
        Check(window.FindControl<Button>("SortLogical")!.Content is StackPanel arrow && arrow.Children.Last() is TextBlock { Text: "\uF148" }, "Sort arrow");
        window.CaptureRenderedFrame()!.Save(Path.Combine(dir, "sort.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.SetMark(file, false);
        await window.Search().ConfigureAwait(true);
        Check(Visible()[2].Name is "Beta", "Sort after search");
        tree.SelectedIndex = 3;
        await window.Toggle().ConfigureAwait(true);
        Check(Visible()[4].Logical == 10000, "Sort newly expanded children");
        foreach (string column in new[] { "Physical", "Owner", "Modified", "Attributes", "Name" })
            await Click(column).ConfigureAwait(true);
        Check(Visible()[2].Name is "Alpha" && window.FindControl<Button>("SortLogical")!.Content is "Logical", "Switch headers");
        Console.WriteLine("PASS header clicks, direction, marks, selection, search and expansion");
    }

    private static void VerifyPropertiesContract(bool windows, string target, MenuItem[] items)
    {
        var properties = items.Where(item => item.Header is "Properties").ToArray();
        Check(windows
            ? properties is [{ Icon: TextBlock, Tag: string path }] && string.Equals(path, target, StringComparison.Ordinal)
            : properties.Length == 0, "Properties menu availability, icon or target");
    }

    private static void VerifyPropertiesFixture()
    {
        const string target = @"C:\Folder with spaces";
        var correct = new MenuItem { Header = "Properties", Icon = new TextBlock(), Tag = target };
        VerifyPropertiesContract(true, target, [correct]);
        VerifyPropertiesContract(false, target, []);
        foreach (var invalid in new MenuItem[][] { [], [correct, correct], [new() { Header = "Properties", Tag = target }],
                     [new() { Header = "Properties", Tag = @"C:\Other", Icon = new TextBlock() }] })
        {
            try { VerifyPropertiesContract(true, target, invalid); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Invalid Properties fixture accepted");
        }
        try { VerifyPropertiesContract(false, target, [correct]); }
        catch (InvalidOperationException)
        {
            Console.WriteLine("PASS Properties fixtures and five negative controls");
            return;
        }
        throw new InvalidOperationException("Properties exposed outside Windows");
    }

    private static async Task<MenuItem[]> ContextItems(MainWindow window, ListBox tree, int index)
    {
        window.CaptureRenderedFrame()?.Dispose();
        var row = (ListBoxItem)tree.ContainerFromIndex(index)!;
        var point = row.TranslatePoint(new Point(155, 15), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, Avalonia.Input.MouseButton.Right);
        window.MouseUp(point, Avalonia.Input.MouseButton.Right);
        await Task.Delay(30).ConfigureAwait(true);
        Check(window.ViewMenu.IsOpen, "Right click did not open scope menu");
        var items = window.ViewMenu.Items.Cast<MenuItem>().ToArray();
        VerifyPropertiesContract(OperatingSystem.IsWindows(), ((Row)row.DataContext!).Path, items);
        return items.Where(item => item.Header is not "Properties").ToArray();
    }

    private static async Task ClickScope(MainWindow window, MenuItem item)
    {
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        window.ViewMenu.Close();
        while (!window.FindControl<ListBox>("Tree")!.IsEnabled) await Task.Delay(5).ConfigureAwait(true);
    }

    private static async Task VerifyScope(MainWindow window, ListBox tree, string dir)
    {
        Row[] Rows() => tree.Items.Cast<Row>().ToArray();
        var folder = Rows()[2];
        var menu = await ContextItems(window, tree, 2).ConfigureAwait(true);
        Check(menu is [{ Header: "Set View Scope" }], "Unscoped menu");
        await ClickScope(window, menu[0]).ConfigureAwait(true);
        var scoped = Rows();
        Check(scoped.Length == 3 && scoped[0].Path.Equals(folder.Path, StringComparison.Ordinal), "Wrong scope");
        window.CaptureRenderedFrame()!.Save(Path.Combine(dir, "scope.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.SetMark(scoped[1], true);
        await window.Search().ConfigureAwait(true);
        Check(Rows()[1].Marked && Rows()[0].Level == 0, "Scope or mark lost on reload");
        window.SetMark(Rows()[1], false);
        menu = await ContextItems(window, tree, 1).ConfigureAwait(true);
        Check(menu is [{ Header: "Restore View Scope" }], "File menu should only restore");
        await ClickScope(window, menu[0]).ConfigureAwait(true);
        VerifyScopeContract([Row.Leaf(scoped[0].Path), scoped[1].Name, scoped[2].Name], scoped[0].Level == 0,
            scoped.Skip(1).All(r => r.CanMark), Rows() is [{ Device: true }, _, { Name: "Alpha" }, { Name: "Beta" }]);
        menu = await ContextItems(window, tree, 0).ConfigureAwait(true);
        await ClickScope(window, menu[0]).ConfigureAwait(true);
        Check(Rows()[0].Device && window.FindControl<Button>("RestoreScope")!.IsVisible, "Device scope");
        menu = await ContextItems(window, tree, 2).ConfigureAwait(true);
        Check(menu is [{ Header: "Set View Scope" }, { Header: "Restore View Scope" }], "Nested menu");
        await ClickScope(window, menu[1]).ConfigureAwait(true);
        Console.WriteLine("PASS right-click folder, device, file restore, reload and marks");
    }

    private static async Task VerifyWindow(string dir, string root, string db, string a, string b)
    {
        await Catalog.CreateAsync([root], db).ConfigureAwait(true);
        var window = new MainWindow();
        window.Show();
        var tree = window.FindControl<ListBox>("Tree")!;
        var status = window.FindControl<TextBlock>("Status")!;
        var path = window.FindControl<TextBox>("PathFilter")!;
        var name = window.FindControl<TextBox>("NameFilter")!;
        Row[] Rows() => tree.Items.Cast<Row>().ToArray();
        await window.Search(db).ConfigureAwait(true);
        Check(Rows() is [{ Device:true }, { Level:1 }, { Name:"Alpha" }, { Name:"Beta" }], status.Text!);
        tree.SelectedIndex = 2;
        await VerifyScope(window, tree, dir).ConfigureAwait(true);
        tree.SelectedIndex = 2;
        var branch = (Row)tree.SelectedItem!;
        await window.Toggle().ConfigureAwait(true);
        Check(Rows().Length == 6 && Rows()[3].File, "Expand");
        await VerifyHeaders(window, tree, dir).ConfigureAwait(true);
        window.CaptureRenderedFrame()!.Save(Path.Combine(dir, "viewer.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        tree.SelectedIndex = 2;
        await window.Toggle().ConfigureAwait(true);
        Check(Rows().Length == 4, "Collapse");
        path.Text = "ALPHA";
        name.Text = "*.PDF";
        await window.Search().ConfigureAwait(true);
        Check(Rows().Length == 4 && string.Equals(Rows()[3].Path, a, StringComparison.Ordinal), "Combined path and filename search");
        File.WriteAllBytes(a, new byte[111]);
        File.WriteAllBytes(b, new byte[222]);
        await window.Scan(branch).ConfigureAwait(true);
        Check(Rows()[3].Logical == 111 && Rows()[1].Logical == 20161, "Partial totals: " + status.Text);
        path.Text = name.Text = "";
        await window.Search().ConfigureAwait(true);
        Check(Rows()[3].Logical == 20000 && Rows()[2].Logical == 161, "Sibling isolation");
        await window.Scan(null).ConfigureAwait(true);
        Check(Rows()[1].Logical == 383 && Rows()[3].Logical == 222, "Full scan: " + status.Text);
        await VerifyDevice(window, Rows()[0], b, tree).ConfigureAwait(true);
        await CheckReview(window, dir).ConfigureAwait(true);
        name.Text = "missing";
        await window.Search().ConfigureAwait(true);
        Check(Rows().Length == 0, "Empty result");
        window.Close();
        Console.WriteLine("PASS tree, filters, scoped and full refresh, ancestor totals, unchanged sibling, empty result. " + dir);
    }

    // 2027-01-01. Blockers must identify both the marked root and each failing child.
    private static void CheckBlockers(string root, string[] expected, string report, bool canDelete)
    {
        Check(!canDelete && report.Contains(root, StringComparison.Ordinal)
            && expected.All(p => report.Contains(p, StringComparison.Ordinal))
            && report.Contains("Access denied", StringComparison.Ordinal)
            && report.Contains("List folder", StringComparison.Ordinal)
            && report.Contains("permission", StringComparison.OrdinalIgnoreCase), "Incomplete review " + report);
    }

    private static bool ValidSubset(string[] eligible, string[] retained, long logical, long? physical, bool authorized, long? expectedPhysical = 4096)
        => eligible.SequenceEqual(["safe"]) && retained.SequenceEqual(["blocked", "parent"])
            && logical == 5 && physical == expectedPhysical && !authorized;

    private static void CheckSubsetFixture()
    {
        string[] keep = ["blocked", "parent"];
        Check(ValidSubset(["safe"], keep, 5, 4096, false)
            && !ValidSubset(["safe", "parent"], keep, 5, 4096, false)
            && !ValidSubset(["blocked"], keep, 5, 4096, false)
            && !ValidSubset(["safe"], ["blocked"], 5, 4096, false)
            && !ValidSubset(["safe"], keep, 10, 4096, false)
            && !ValidSubset(["safe"], keep, 5, null, false)
            && !ValidSubset(["safe"], keep, 5, 4096, true), "Unsafe subset");
        Console.WriteLine("PASS subset, sizes and six negative controls");
    }

    private static void VerifyScopeContract(string[] names, bool rootAtZero, bool childrenMarkable, bool restored)
    {
        Check(names.SequenceEqual(["Alpha", "Annual report.pdf", "Notes.txt"], StringComparer.Ordinal) && rootAtZero && childrenMarkable && restored,
            "Scope did not preserve tree semantics");
    }

    private static void VerifyGitStates(string[] states)
        => Check(states.SequenceEqual(["None", "Clean", "Dirty", "Dirty", "Unknown"], StringComparer.Ordinal), string.Join(",", states));

    private static void CheckBlockerFixture()
    {
        string[] paths = ["first-child", "second-child"];
        const string report = "Marked root-A List folder Access denied first-child second-child Check permissions";
        CheckBlockers("root-A", paths, report, false);
        foreach (var part in new[] { "root-A", "first-child", "second-child", "List folder", "Access denied", "permissions", "button" })
        {
            try { CheckBlockers("root-A", paths, report.Replace(part, "", StringComparison.Ordinal), part is "button"); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Accepted incomplete review " + part);
        }
        Console.WriteLine("PASS blocked review fixture and seven negative controls");
    }

    private static async Task<Window> ClickAndWait(MainWindow window, Button button)
    {
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 500 && window.OwnedWindows.Count == 0; i++) await Task.Delay(10).ConfigureAwait(true);
        var modal = (Window)window.OwnedWindows.Single();
        modal.CaptureRenderedFrame()?.Dispose();
        return modal;
    }

    private static Button Command(Window dialog, string label) => dialog.GetVisualDescendants().OfType<Button>()
        .Single(b => string.Equals(b.Content as string, label, StringComparison.Ordinal));

    // Read-only reproduction. Never invoke a deletion command on the external catalog.
    private static async Task VerifyDenied(string db, string dir)
    {
        var window = new MainWindow();
        window.Show();
        await window.Search(db).ConfigureAwait(true);
        string root = Environment.GetEnvironmentVariable("SC_REVIEW_ROOT") ?? throw new InvalidOperationException("Set SC_REVIEW_ROOT");
        var target = window.FindControl<ListBox>("Tree")!.Items.Cast<Row>().Single(r => string.Equals(r.Path, root, StringComparison.Ordinal));
        window.SetMark(target, true);
        var dialog = await ClickAndWait(window, window.FindControl<Button>("ReviewMarked")!).ConfigureAwait(true);
        dialog.CaptureRenderedFrame()!.Save(Path.Combine(dir, "blocked.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        var tabs = dialog.GetVisualDescendants().OfType<TabControl>().Single();
        var problems = (ListBox)((TabItem)tabs.Items[0]!).Content!;
        var report = string.Join("\n", problems.Items.Cast<string>());
        CheckBlockers(root, Directory.GetDirectories(Environment.GetEnvironmentVariable("SC_REVIEW_CHILDREN") ?? throw new InvalidOperationException("Set SC_REVIEW_CHILDREN")),
            report, Command(dialog, "Delete marked").IsEnabled);
        Check(report.Contains("Unknown physical", StringComparison.Ordinal), "Inaccessible size");
        Console.WriteLine("PASS live read-only dialog " + problems.ItemCount + " problems. " + Path.Combine(dir, "blocked.png"));
        dialog.Close();
        window.Close();
    }

    private static async Task VerifyRecheck(string dir)
    {
        string root = Directory.CreateDirectory(Path.Combine(dir, "recheck")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(root, "branch")).FullName;
        string first = Path.Combine(folder, "a"), last = Path.Combine(folder, "z");
        File.WriteAllBytes(first, new byte[12]);
        File.WriteAllBytes(last, new byte[34]);
        var db = Path.Combine(dir, "recheck.sqlite");
        await Catalog.CreateAsync([root], db).ConfigureAwait(true);
        var row = new Row(0, folder, 2, 46, null, "", "", "");
        var batch = new DeletionBatch(db, [row], CancellationToken.None, true);
        File.WriteAllBytes(last, new byte[35]);
        try { batch.Delete(CancellationToken.None); throw new InvalidOperationException("Stale review accepted"); }
        catch (IOException) { Check(File.Exists(first) && File.Exists(last), "Deleted despite changed review"); }
        Console.WriteLine("PASS stale subset refused before any removal");
        if (!OperatingSystem.IsWindows()) return;
        await Catalog.RefreshAsync(db).ConfigureAwait(true);
        var retry = new DeletionBatch(db, [row], CancellationToken.None, true);
        using var held = File.Open(first, FileMode.Open, FileAccess.Read, FileShare.Read);
        retry.Delete(CancellationToken.None);
        Check(retry.DeletedFiles == 1 && retry.DeletedBytes == 35 && File.Exists(first) && !File.Exists(last)
            && retry.Failures.Any(p => string.Equals(p.Path, first, StringComparison.Ordinal)), "Locked file did not allow sibling deletion");
        Console.WriteLine("PASS locked file retained and reported, later sibling removed");
    }

    private static async Task VerifyAgentSubset(MainWindow window)
    {
        var agent = new MainWindow.AgentTools(window);
        using var normal = System.Text.Json.JsonDocument.Parse(await agent.Review().ConfigureAwait(true));
        Check(normal.RootElement.GetProperty("token").ValueKind == System.Text.Json.JsonValueKind.Null, "Blocked token");
        using var subset = System.Text.Json.JsonDocument.Parse(await agent.Review(true).ConfigureAwait(true));
        var response = subset.RootElement;
        Check(response.GetProperty("eligible").GetArrayLength() == 1 && response.GetProperty("blocked").GetArrayLength() == 1
            && response.GetProperty("bytes").GetInt64() == 5, "MCP details");
        try { await agent.Delete(response.GetProperty("token").GetString()!, "DELETE MARKED").ConfigureAwait(true); }
        catch (ModelContextProtocol.McpException) { Console.WriteLine("PASS MCP subset requires separate confirmation"); return; }
        throw new InvalidOperationException("Wrong confirmation accepted");
    }

    /// <summary>TR-SIZECATALOG-DELETE-001 / ac-delete-tr. A canceled delete must not start refresh.</summary>
    private static async Task VerifyCanceledDeletion(string dir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dir, "cancel-deletion")).FullName;
        var selected = Directory.CreateDirectory(Path.Combine(root, "selected")).FullName;
        File.WriteAllText(Path.Combine(selected, "original.txt"), "keep it");
        var db = Path.Combine(dir, "cancel-deletion.sqlite");
        await Catalog.CreateAsync([root], db).ConfigureAwait(true);
        var window = new MainWindow();
        window.Show();
        await window.Search(db).ConfigureAwait(true);
        var tree = window.FindControl<ListBox>("Tree")!;
        window.SetMark(tree.Items.Cast<Row>().Single(row => row.Name is "selected"), true);
        var agent = new MainWindow.AgentTools(window);
        using var review = System.Text.Json.JsonDocument.Parse(await agent.Review().ConfigureAwait(true));
        string token = review.RootElement.GetProperty("token").GetString()!;
        File.WriteAllText(Path.Combine(root, "new-unscanned-file.txt"), "refresh would discover this");

        var status = window.FindControl<TextBlock>("Status")!;
        var cancel = window.FindControl<Button>("Cancel")!;
        status.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty && status.Text is "Permanently deleting reviewed paths…")
                cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        };
        await window.DeleteBatch(token).ConfigureAwait(true);
        var inventory = new Inventory(db, "", "", CancellationToken.None);
        Check(status.Text is "Operation canceled." && inventory.Count == 1 && Directory.Exists(selected),
            "Canceled deletion must preserve selection and skip the follow-up refresh");
        window.Close();
        Console.WriteLine("PASS canceled deletion skips catalog refresh");
    }

    private static async Task VerifySubset(string dir)
    {
        string root = Directory.CreateDirectory(Path.Combine(dir, "isolated")).FullName;
        string parent = Directory.CreateDirectory(Path.Combine(root, "parent")).FullName;
        string safe = Path.Combine(parent, "safe"), blocked = Path.Combine(parent, "blocked");
        File.WriteAllBytes(safe, new byte[5]);
        File.WriteAllBytes(blocked, new byte[7]);
        string db = Path.Combine(dir, "subset.sqlite");
        await Catalog.CreateAsync([root], db).ConfigureAwait(true);
        File.WriteAllBytes(blocked, new byte[8]);
        var window = new MainWindow();
        window.Show();
        await window.Search(db).ConfigureAwait(true);
        var tree = window.FindControl<ListBox>("Tree")!;
        var target = tree.Items.Cast<Row>().Single(r => r.Name is "parent");
        window.SetMark(target, true);
        var batch = new DeletionBatch(db, [target], CancellationToken.None);
        Check(batch.Blocked.Count == 1 && batch.Blocked[0].Reason.Contains("7 to 8", StringComparison.Ordinal)
            && !batch.CanDelete && batch.Bytes == 5 && batch.Eligible.Single().Path.Equals(safe, StringComparison.Ordinal)
            && batch.Retained.Single().Equals(parent, StringComparison.Ordinal), "Subset or sizes incorrect");
        var expected = new Inventory(db, "", "", CancellationToken.None).Children(target, CancellationToken.None).Single(i => i.Name is "safe");
        Check(ValidSubset(batch.Eligible.Select(i => Row.Leaf(i.Path)).ToArray(),
            [Row.Leaf(batch.Blocked[0].Path), Row.Leaf(batch.Retained[0])], batch.Bytes, batch.PhysicalBytes, batch.CanDelete, expected.Physical), "Bound subset");
        await VerifyAgentSubset(window).ConfigureAwait(true);
        var review = await ClickAndWait(window, window.FindControl<Button>("ReviewMarked")!).ConfigureAwait(true);
        Check(!Command(review, "Delete marked").IsEnabled, "Default allowed blocked deletion");
        var subset = await ClickAndWait(window, Command(review, "Review deletable items…")).ConfigureAwait(true);
        subset.CaptureRenderedFrame()!.Save(Path.Combine(dir, "subset.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Check(File.Exists(safe) && File.Exists(blocked), "Override bypassed confirmation");
        var delete = Command(subset, "Delete eligible items");
        Check(delete.IsEnabled, "Eligible subset unavailable");
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 500 && (File.Exists(safe) || !tree.IsEnabled); i++) await Task.Delay(10).ConfigureAwait(true);
        var status = window.FindControl<TextBlock>("Status")!.Text!;
        Check(!File.Exists(safe) && File.ReadAllBytes(blocked).Length == 8 && Directory.Exists(parent)
            && status.Contains("Deleted 1", StringComparison.Ordinal), status);
        window.Close();
        Console.WriteLine("PASS explicit subset confirmation, safe sibling removed, changed file and parent kept. " + status);
    }

    private static async Task CheckReview(MainWindow window, string dir)
    {
        window.CaptureRenderedFrame()?.Dispose();
        var checks = window.GetVisualDescendants().OfType<CheckBox>()
            .Where(c => c.IsVisible && c.DataContext is Row { CanMark: true }).ToArray();
        Check(checks.Length == 2, "Markable rows");
        foreach (var check in checks)
        {
            check.IsChecked = true;
            check.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        var review = window.FindControl<Button>("ReviewMarked")!;
        Check(review.Content is "Review marked (2)", "Batch marks");
        review.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 200 && window.OwnedWindows.Count == 0; i++)
            await Task.Delay(10).ConfigureAwait(true);
        var modal = (Window)window.OwnedWindows.Single();
        modal.CaptureRenderedFrame()!.Save(Path.Combine(dir, "review.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        var choice = modal.GetVisualDescendants().OfType<CheckBox>().First();
        choice.IsChecked = false;
        choice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(review.Content is "Review marked (1)", "Unmark inside review");
        modal.Close();
        await Task.Delay(30).ConfigureAwait(true);
        Check(Directory.Exists(Path.Combine(dir, "Documents", "Alpha")), "Cancel review");
        Console.WriteLine("PASS grid marks, review dialog, unmark and cancel");
    }

    private static async Task VerifyDevice(MainWindow window, Row device, string file, ListBox tree)
    {
        File.WriteAllBytes(file, new byte[345]);
        await window.Scan(device).ConfigureAwait(true);
        Check(tree.Items.Cast<Row>().First().Logical == 506, "Device refresh");
        Console.WriteLine("PASS selected device refresh");
    }
}
