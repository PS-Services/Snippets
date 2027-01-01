using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Snippets.SizeCatalog;

internal static class Allocation
{
    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint Links;
        public byte DeletePending, Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        public ulong Volume, Low, High;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind,
        out StandardInfo info, int length);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool GetId(SafeFileHandle handle, int kind, out FileId info, int length);

    /// <summary>Reads allocated bytes and hard-link identity. Missing allocation is represented by null.</summary>
    /// <remarks>2027-01-01. TR-SIZECATALOG-SCAN-001 / ac-scan-tr. Request and validate STATX_BLOCKS.</remarks>
    public static (long? Bytes, string? LinkKey) Read(string path)
    {
        if (!OperatingSystem.IsWindows()) return Unix(path);
        // Metadata only, share read/write/delete and avoid recalling offline data.
        using var handle = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x00100000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 1, out var info, Marshal.SizeOf<StandardInfo>()))
            throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        if (info.Links <= 1) return (info.AllocationSize, null);
        if (!GetId(handle, 18, out var id, Marshal.SizeOf<FileId>()))
            throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        return (info.AllocationSize, $"{id.Volume:X16}{id.High:X16}{id.Low:X16}");
    }

    // Linux statx has a fixed layout across architectures.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    internal struct StatxInfo
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint User;
        [FieldOffset(24)] public uint Group;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(48)] public long Blocks;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int dir, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out StatxInfo info);

    internal static StatxInfo Metadata(string path)
    {
        if (!OperatingSystem.IsLinux()) throw new IOException("Allocated size unavailable on this platform.");
        // STATX_NLINK | STATX_UID | STATX_GID | STATX_INO | STATX_SIZE | STATX_BLOCKS
        const uint requested = 0x71c;
        if (Statx(-100, path, 0, requested, out var stat) != 0)
            throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        return stat;
    }

    internal const uint OwnerMask = 0x18; // STATX_UID | STATX_GID
    private const uint LinkMask = 0x104; // STATX_NLINK | STATX_INO
    private const uint BlocksMask = 0x400;

    private static (long?, string?) Unix(string path)
    {
        var stat = Metadata(path);
        long? bytes = (stat.Mask & BlocksMask) != 0 ? checked(stat.Blocks * 512) : null;
        string? link = (stat.Mask & LinkMask) == LinkMask && stat.Links > 1
            ? $"{stat.Major:X}:{stat.Minor:X}:{stat.Inode:X}"
            : null;
        return (bytes, link);
    }
}
