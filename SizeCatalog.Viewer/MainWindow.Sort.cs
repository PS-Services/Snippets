using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SizeCatalog.Viewer;

public partial class MainWindow
{
    private string? sortColumn;
    private bool descending;

    private async void HeaderClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string column })
            await SortRows(column, descending: string.Equals(column, sortColumn, StringComparison.Ordinal) && !descending).ConfigureAwait(true);
    }

    /// <summary>Reorder visible siblings without changing the catalog, expansion, marks or selection.</summary>
    internal Task SortRows(string column, bool descending)
    {
        var headers = Headers.Children.OfType<Button>().ToArray();
        var active = headers.SingleOrDefault(h => string.Equals(h.Tag as string, column, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Unknown column.", nameof(column));
        string key = (string)active.Tag!;
        return Run("Sorting…", async token =>
        {
            var selected = Selected;
            var ordered = await Task.Run(() => OrderTree(rows, key, descending, token), token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            sortColumn = key;
            this.descending = descending;
            foreach (var header in headers)
            {
                string label = header.Tag switch
                {
                    "Name" => "Device / folder / file",
                    "Modified" => "Modified (UTC)",
                    _ => (string)header.Tag!,
                };
                var direction = header != active ? "" : descending ? " descending" : " ascending";
                header.Content = header != active ? label : WithIcon(label, descending ? "\uF148" : "\uF19B", trailing: true);
                AutomationProperties.SetName(header, "Sort by " + label + direction);
            }
            rows = ordered;
            Tree.ItemsSource = rows;
            Tree.SelectedItem = selected;
            if (Tree.SelectedIndex >= 0) Tree.ScrollIntoView(Tree.SelectedIndex);
            else if (rows.Count > 0) Tree.ScrollIntoView(0);
        });
    }

    /// <summary>2027-01-01. Group by visible parent, sort each group and rebuild preorder without recursion.
    /// A newly expanded branch can start at any level. A missing physical measurement sorts last.</summary>
    internal static List<Row> OrderTree(List<Row> source, string? column, bool desc, CancellationToken token)
    {
        if (column == null || source.Count < 2) return source;
        var children = new Dictionary<Row, List<Row>>(ReferenceEqualityComparer.Instance);
        var parents = new Stack<Row>();
        var roots = new List<Row>();
        foreach (var row in source)
        {
            token.ThrowIfCancellationRequested();
            while (parents.TryPeek(out var ancestor) && ancestor.Level >= row.Level) parents.Pop();
            if (parents.TryPeek(out var parent))
            {
                if (!children.TryGetValue(parent, out var group)) children[parent] = group = [];
                group.Add(row);
            }
            else roots.Add(row);
            parents.Push(row);
        }

        var pending = new Stack<Row>();
        void Push(List<Row> siblings)
        {
            siblings.Sort((left, right) => Compare(left, right, column, desc));
            for (int i = siblings.Count - 1; i >= 0; i--) pending.Push(siblings[i]);
        }
        Push(roots);
        var result = new List<Row>(source.Count);
        while (pending.TryPop(out var next))
        {
            token.ThrowIfCancellationRequested();
            result.Add(next);
            if (children.TryGetValue(next, out var group)) Push(group);
        }
        return result;
    }

    private static int Compare(Row left, Row right, string column, bool desc)
    {
        // 2027-01-01. Windows keeps folders first regardless of direction or missing sizes.
        if (OperatingSystem.IsWindows() && left.File != right.File)
            return left.File ? 1 : -1;

        var text = StringComparer.OrdinalIgnoreCase;
        var a = desc ? right : left;
        var b = desc ? left : right;
        if (column is "Physical" && left.Physical.HasValue != right.Physical.HasValue)
            return left.Physical.HasValue ? -1 : 1;
        int order = column switch
        {
            "Name" => text.Compare(a.Name, b.Name),
            "Logical" => Nullable.Compare(a.Logical, b.Logical),
            "Physical" => Nullable.Compare(a.Physical, b.Physical),
            "Owner" => text.Compare(a.Owner, b.Owner),
            "Modified" => string.CompareOrdinal(a.Modified, b.Modified),
            "Attributes" => text.Compare(a.Attributes, b.Attributes),
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
        return order != 0 ? order : string.CompareOrdinal(left.Path, right.Path);
    }
}