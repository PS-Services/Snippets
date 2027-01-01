using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SizeCatalog.Viewer;

/// <summary>2027-01-01. Invoke the native Properties command for a cataloged Windows path.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProperties
{
    private const uint ShopFilePath = 2;

    internal static void Show(nint owner, string path)
    {
        bool drive = path.Length == 2 && char.IsAsciiLetter(path[0]) && path[1] == ':';
        if (drive) path += Path.DirectorySeparatorChar;
        if (!Path.IsPathFullyQualified(path))
            throw new IOException($"The catalog path is not a fully qualified Windows path: {path}");
        if (!SHObjectProperties(owner, ShopFilePath, path, null))
            throw new IOException($"Windows could not open Properties for {path}. Check that the item is available.");
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHObjectProperties(nint owner, uint objectType, string objectName, string? page);
}
