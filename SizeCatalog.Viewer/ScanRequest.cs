using Snippets.SizeCatalog;

namespace SizeCatalog.Viewer;

internal sealed record ScanRequest(string Database, int Workers, string? Folder = null, string? Drive = null,
    bool ReplaceRoots = false)
{
    public string[] Roots()
    {
        if (Drive == null && Folder == null) return Catalog.SystemRoots();
        var path = Path.GetFullPath(Drive ?? Folder!);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
        return [path];
    }
}
