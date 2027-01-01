using Avalonia;
using Avalonia.Media;
using System.Globalization;

namespace SizeCatalog.Viewer;

internal sealed record Row(long Id, string Path, int Level, long? Logical, long? Physical, string Owner,
    string Modified, string Attributes, bool File = false, bool Expanded = false, Row[]? Roots = null)
{
    public GitBadge Git { get; init; } = GitBadge.None;
    public bool ScopeChild { get; init; }
    public bool CanMark => Level >= 2 || ScopeChild;
    public bool Marked { get; set; }
    public bool Device => Roots != null;
    public string Name => CanMark ? Leaf(Path) : Path;
    public static string Leaf(string path) => path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];
    public string Arrow => File ? "" : Expanded ? "\uF2A3" : "\uF2B0";
    public string Kind => Device ? "Device" : File ? "File" : "Folder";
    public Thickness Indent => new(Math.Min(Level * 18, 216), 0, 0, 0);
    public string LogicalText => Format(Logical);
    public string PhysicalText => Format(Physical);
    public string Date => Modified.Length >= 16 ? Modified[..16].Replace('T', ' ') : "—";
    public FontWeight Weight => File ? FontWeight.Normal : FontWeight.SemiBold;
    public IBrush Tint => Device ? Brushes.Teal : File ? Brushes.SlateGray : Brushes.DarkGoldenrod;
    public string IconGlyph => Device ? "\uE6E3" : File ? "\uF378" : Expanded ? "\uF42E" : "\uF418";
    internal static string Format(long? value)
    {
        if (value is null) return "—";
        string[] units = ["B","KiB","MiB","GiB","TiB","PiB","EiB"];
        double amount = value.Value;
        int i = 0;
        while (amount >= 1024 && i < units.Length - 1) { amount /= 1024; i++; }
        return amount.ToString("N" + (i == 0 ? "0" : "2"), CultureInfo.CurrentCulture) + " " + units[i];
    }
}
