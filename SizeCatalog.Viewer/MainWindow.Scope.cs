using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace SizeCatalog.Viewer;

public partial class MainWindow
{
    private Row? viewScope;
    internal ContextMenu ViewMenu { get; } = new();
    private static readonly FontFamily Symbols = new("avares://SizeCatalog.Viewer/Assets#FluentSystemIcons-Regular");

    private static TextBlock Glyph(string code) => new()
    {
        Text = code, FontFamily = Symbols, FontSize = 16, FontWeight = FontWeight.Normal,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
    };

    private static StackPanel WithIcon(string label, string code, bool trailing = false)
    {
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        var text = new TextBlock { Text = label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        panel.Children.Add(trailing ? text : Glyph(code));
        panel.Children.Add(trailing ? Glyph(code) : text);
        return panel;
    }

    private void SetupCommands()
    {
        NewScan.Content = WithIcon("New scan…", "\uEA54");
        Open.Content = WithIcon("Open catalog…", "\uF42E");
        All.Content = WithIcon("Refresh all", "\uF190");
        Partial.Content = WithIcon("Refresh selected", "\uF13D");
        Apply.Content = WithIcon("Search", "\uF68F");
        Clear.Content = WithIcon("Clear", "\uE60D");
        RestoreScope.Content = WithIcon("Restore View Scope", "\uF19F");
        RestoreScope.Click += async (_, _) => await ChangeScope(null).ConfigureAwait(true);
        Open.Click += async (_, _) => await Browse().ConfigureAwait(true);
        Apply.Click += async (_, _) => await Search().ConfigureAwait(true);
        Tree.ContextRequested += ScopeMenu;
    }

    private void ScopeMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (operation != null || inventory == null) return;
        var row = e.TryGetPosition(Tree, out var point)
            ? (Tree.InputHitTest(point) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as Row
            : Selected;
        var menu = ViewMenu;
        menu.Items.Clear();
        if (row is { File: false })
        {
            Tree.SelectedItem = row;
            var set = new MenuItem { Header = "Set View Scope", Icon = Glyph("\uF781") };
            set.Click += async (_, _) => await ChangeScope(row).ConfigureAwait(true);
            menu.Items.Add(set);
        }
        if (viewScope != null)
        {
            var restore = new MenuItem { Header = "Restore View Scope", Icon = Glyph("\uF19F") };
            restore.Click += async (_, _) => await ChangeScope(null).ConfigureAwait(true);
            menu.Items.Add(restore);
        }
        if (OperatingSystem.IsWindows() && row != null)
        {
            var properties = new MenuItem { Header = "Properties", Icon = Glyph("\uF4A3"), Tag = row.Path };
            properties.Click += (_, _) => ShowWindowsProperties(row.Path);
            menu.Items.Add(properties);
        }
        if (menu.Items.Count == 0) return;
        e.Handled = true;
        menu.Open(Tree);
    }

    /// <summary>2027-01-01. Open Windows Properties for the row that invoked the menu.</summary>
    private void ShowWindowsProperties(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { InvokeWindowsProperties(path); }
        catch (Exception error) when (error is IOException or InvalidOperationException) { Status.Text = error.Message; }
    }

    private void InvokeWindowsProperties(string path)
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var owner })
            throw new InvalidOperationException("Properties requires a Windows desktop viewer session.");
        WindowsProperties.Show(owner, path);
    }

    /// <summary>2027-01-01. Scope changes only the visible tree. The inventory, filters and refresh roots remain unchanged.</summary>
    internal Task ChangeScope(Row? scope)
    {
        if (inventory == null || scope != null && (scope.File || !rows.Contains(scope)))
            throw new InvalidOperationException("Choose a visible device or folder.");
        var data = inventory;
        return Run("Updating view…", async token =>
        {
            var result = await Task.Run(() => BuildView(data, scope, token), token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Display(data, result.List, result.Scope, "");
            Tree.Focus();
        });
    }

    private (List<Row> List, Row? Scope) BuildView(Inventory data, Row? scope, CancellationToken token)
    {
        var list = new List<Row>();
        if (scope is { Device: false })
        {
            var folder = data.FindScope(scope.Path);
            if (folder != null)
            {
                AddBranch(data, folder, list, token);
                return (OrderTree(list, sortColumn, descending, token), folder);
            }
            scope = null;
        }
        foreach (var device in data.Devices)
        {
            if (scope != null && !string.Equals(scope.Path, device.Path, StringComparison.Ordinal)) continue;
            list.Add(device with { Expanded = true });
            foreach (var root in device.Roots!) AddBranch(data, root, list, token);
        }
        return (OrderTree(list, sortColumn, descending, token), scope);
    }

    private static void AddBranch(Inventory data, Row branch, List<Row> list, CancellationToken token)
    {
        while (true)
        {
            var children = data.Children(branch, token);
            list.Add(branch with { Expanded = true });
            if (data.Filtered && children is [{ File: false } only] && branch.Level < 64)
            {
                branch = only;
                continue;
            }
            list.AddRange(children);
            break;
        }
    }
}