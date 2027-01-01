namespace Snippets.SizeCatalog;

/// <summary>Observations in the current scan, before reconciliation with prior records.</summary>
public sealed record ScanProgress(string Phase, long Files, long Folders, long LogicalBytes, long Issues, string? Path);
