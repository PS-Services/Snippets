using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Snippets.SizeCatalog;

namespace SizeCatalog.Viewer;

#pragma warning disable MA0004
public partial class MainWindow
{
    private readonly Dictionary<string, Row> marked = new(StringComparer.Ordinal);
    private DeletionBatch? review;
    private string? lastError;
    private List<DeletionBatch.Problem> lastDeletionFailures = [];

    private void UpdateMarks()
    {
        ReviewMarked.Content = $"Review marked ({marked.Count})";
        ReviewMarked.IsEnabled = operation == null && marked.Count > 0;
    }

    private void ApplyMarks()
    {
        foreach (var row in rows) row.Marked = marked.ContainsKey(row.Path);
        UpdateMarks();
    }

    private void MarkClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not CheckBox { DataContext: Row row } box) return;
        args.Handled = true;
        try { SetMark(row, box.IsChecked == true); }
        catch (Exception ex) { Status.Text = ex.Message; box.IsChecked = row.Marked; }
    }

    internal void SetMark(Row row, bool value)
    {
        if (operation != null || !row.CanMark) throw new InvalidOperationException("Cannot mark this row.");
        if (value && !marked.ContainsKey(row.Path) && marked.Keys.Any(p =>
            DeletionBatch.Contains(p, row.Path) || DeletionBatch.Contains(row.Path, p)))
            throw new InvalidOperationException("Unmark the overlapping folder or descendant first.");
        review = null;
        if (value) marked[row.Path] = row;
        else marked.Remove(row.Path);
        ApplyMarks();
    }

    private void Rebind()
    {
        var index = Tree.SelectedIndex;
        ApplyMarks();
        Tree.ItemsSource = null;
        Tree.ItemsSource = rows;
        Tree.SelectedIndex = index;
    }

    internal async Task PreviewBatch(bool skipBlocked = false)
    {
        review = null;
        var targets = marked.Values.ToArray();
        var db = inventory!.Database;
        await Run("Checking marked paths…", async ct =>
            review = await Task.Run(() => new DeletionBatch(db, targets, ct, skipBlocked), ct));
    }

    private enum ReviewChoice { Cancel, Retry, Subset, Delete }

    private async Task ReviewDialog()
    {
        bool subset = false;
        while (marked.Count != 0)
        {
            await PreviewBatch(subset);
            var batch = review;
            var choice = await ShowReview(batch);
            Rebind();
            if (choice == ReviewChoice.Cancel) { review = null; return; }
            if (choice == ReviewChoice.Delete && batch is { CanDelete: true } && batch == review)
            {
                await DeleteBatch(batch.Token);
                if (batch.Failures.Count > 0) await ShowFailures(batch);
                return;
            }
            subset = choice == ReviewChoice.Subset;
        }
    }

    private Window ReviewWindow(string title) => new()
    {
        Title = title, Width = 900, Height = 640, MinWidth = 670, MinHeight = 460, Icon = Icon,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private static ListBox ReportList(IEnumerable<string> lines) => new()
    {
        ItemsSource = lines,
        ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((text, _) =>
            new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(4, 6) }),
    };

    private static Control DetailsPanel(DeletionBatch batch)
    {
        var tabs = new TabControl();
        if (batch.Blocked.Count > 0)
            tabs.Items.Add(new TabItem { Header = $"Blocked ({batch.Blocked.Count:N0})",
                Content = ReportList(batch.Blocked.Select(p => p.ToString())) });
        tabs.Items.Add(new TabItem { Header = $"Eligible ({batch.Eligible.Count:N0})",
            Content = ReportList(batch.Eligible.Select(i =>
                $"{(i.Directory ? "Folder" : "File")}   ·   {i.Path}\n{DeletionBatch.Sizes(i.Logical, i.Physical)}")) });
        if (batch.Retained.Count > 0)
            tabs.Items.Add(new TabItem { Header = $"Parents kept ({batch.Retained.Count:N0})",
                Content = ReportList(batch.Retained.Select(p => p + "\nContains a blocked item. Remaining size unknown.")) });
        tabs.SelectedIndex = batch.SkipBlocked && batch.Blocked.Count > 0 ? 1 : 0;
        return tabs;
    }

    private static string Count(int number, string noun) => $"{number:N0} {noun}{(number == 1 ? "" : "s")}";

    private static string Summary(DeletionBatch batch)
    {
        string sizes = $"{Count(batch.Files, "file")} and {Count(batch.Folders, "folder")}   ·   {DeletionBatch.Sizes(batch.Bytes, batch.PhysicalBytes)}";
        if (batch.SkipBlocked)
            return "Delete eligible items only?   " + sizes + "\nBlocked paths and their parents stay. New deletion errors will be skipped and reported. This cannot be undone.";
        if (batch.Blocked.Count > 0)
            return $"Deletion blocked   ·   {Count(batch.Blocked.Count, "problem")}   ·   {Count(batch.Retained.Count, "parent folder")} kept\nEligible for separate review   ·   " + sizes;
        return sizes + "\nPermanent deletion includes all descendants, even when filtered out. This cannot be undone.";
    }

    private async Task<ReviewChoice> ShowReview(DeletionBatch? batch)
    {
        var dialog = ReviewWindow(batch?.SkipBlocked == true ? "Review eligible items only" : "Review marked rows");
        var back = new Button { Content = "Cancel", IsCancel = true };
        var subset = new Button { Content = "Review deletable items…", IsVisible = batch is { SkipBlocked: false, Eligible.Count: > 0 } };
        var remove = new Button { Content = batch?.SkipBlocked == true ? "Delete eligible items" : "Delete marked",
            Background = Brushes.DarkRed, Foreground = Brushes.White, IsEnabled = batch?.CanDelete == true };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 15, FontWeight = FontWeight.SemiBold,
            Text = batch == null ? lastError : Summary(batch) };
        var details = batch == null ? null : DetailsPanel(batch);
        var checks = MarkedList(batch, () =>
        {
            if (details != null) details.IsVisible = false;
            subset.IsVisible = false;
            remove.Content = "Review remaining";
            remove.IsEnabled = marked.Count > 0;
            summary.Text = "Selection changed. Review the remaining items to recalculate sizes.";
        });
        var panel = new DockPanel { Margin = new Avalonia.Thickness(24) };
        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Margin = new Avalonia.Thickness(0, 12, 0, 0), Children = { back, subset, remove } };
        var top = new StackPanel { Spacing = 8, Children = { summary,
            new TextBlock { Text = "Uncheck a marked row to exclude it. Folder sizes include descendants. Totals count files once.", TextWrapping = TextWrapping.Wrap },
            checks } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        panel.Children.Add(top);
        if (details != null) panel.Children.Add(details);
        dialog.Content = panel;
        back.Click += (_, _) => dialog.Close(ReviewChoice.Cancel);
        subset.Click += (_, _) => dialog.Close(ReviewChoice.Subset);
        remove.Click += (_, _) => dialog.Close(review == null ? ReviewChoice.Retry : ReviewChoice.Delete);
        return await dialog.ShowDialog<ReviewChoice>(this);
    }

    private ListBox MarkedList(DeletionBatch? batch, Action changed)
    {
        var checks = marked.Values.Select(r =>
        {
            bool incomplete = batch?.Blocked.Any(p => string.Equals(p.Target, r.Path, StringComparison.Ordinal)) == true;
            var box = new CheckBox
            {
                Content = new TextBlock { Text = $"{r.Kind}   ·   {r.Path}\nCatalog   ·   {DeletionBatch.Sizes(r.Logical, r.Physical)}" +
                    (incomplete ? "   ·   Incomplete or changed" : ""), TextWrapping = TextWrapping.Wrap },
                IsChecked = true,
            };
            box.Click += (_, _) => { SetMark(r, box.IsChecked == true); changed(); };
            return box;
        }).ToArray();
        return new ListBox { ItemsSource = checks, MaxHeight = 130 };
    }

    private async Task ShowFailures(DeletionBatch batch)
    {
        var dialog = ReviewWindow("Items that could not be deleted");
        var header = new TextBlock { Text = Status.Text, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 0, 0, 12) };
        var close = new Button { Content = "Close", IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(close, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Avalonia.Thickness(24),
            Children = { header, close, ReportList(batch.Failures.Select(p => p.ToString())) } };
        await dialog.ShowDialog(this);
    }

    /// <summary>Executes a reviewed batch and refreshes affected folders while the operation is active.</summary>
    /// <remarks>2027-01-01. TR-SIZECATALOG-DELETE-001 / ac-delete-tr. Cancel also stops catalog reconciliation.</remarks>
    internal Task DeleteBatch(string token)
    {
        if (review is not { CanDelete: true } batch || !string.Equals(batch.Token, token, StringComparison.Ordinal)
            || operation != null || !string.Equals(inventory?.Database, batch.Database, StringComparison.Ordinal))
            throw new InvalidOperationException("Review the current marks before deletion.");
        review = null;
        return Run("Permanently deleting reviewed paths…", async ct =>
        {
            var parents = batch.Eligible.Select(item => item.Target).Distinct(StringComparer.Ordinal)
                .Select(path => batch.Retained.Contains(path, StringComparer.Ordinal) || batch.Blocked.Any(p => string.Equals(p.Target, path, StringComparison.Ordinal))
                    ? path : Path.GetDirectoryName(path)!).Distinct(StringComparer.Ordinal).ToArray();
            var roots = parents.Where(p => !parents.Any(q => !string.Equals(q, p, StringComparison.Ordinal) && DeletionBatch.Contains(q, p))).ToArray();
            Exception? failure = null;
            try { await Task.Run(() => batch.Delete(ct), ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { failure = ex; }
            lastDeletionFailures = batch.Failures;
            marked.Clear();
            Rebind();
            try
            {
                ct.ThrowIfCancellationRequested();
                await Catalog.RefreshFoldersAsync(batch.Database, roots, (int)(Workers.Value ?? 4), ct);
                await Load(batch.Database, ct, $"Deleted {Count(batch.DeletedFiles, "file")} and {Count(batch.DeletedFolders, "folder")} ({DeletionBatch.Sizes(batch.DeletedBytes, batch.DeletedPhysical)})   ·   {Count(batch.Blocked.Count, "review issue")}   ·   {Count(batch.Failures.Count, "deletion error")}   |   ");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new IOException("Deletion may be partial. Refresh failed. " + ex.Message, ex);
            }
            if (failure != null) throw new IOException("Deletion stopped. Check refreshed catalog. " + failure.Message, failure);
        });
    }
}
