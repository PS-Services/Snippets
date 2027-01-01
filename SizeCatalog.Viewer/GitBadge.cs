using Avalonia.Media;

namespace SizeCatalog.Viewer;

/// <summary>2027-01-01. Git status saved by the scanner for a cataloged working tree.</summary>
internal sealed record GitBadge(string State, string Tip)
{
    internal static GitBadge None { get; } = new("None", "");
    public bool Visible => State is not "None";
    public IBrush Color => State switch
    {
        "Clean" => Brushes.DarkGreen,
        "Dirty" => Brushes.Firebrick,
        _ => Brushes.SlateGray,
    };
}
