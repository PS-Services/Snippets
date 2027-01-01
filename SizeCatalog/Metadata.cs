using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Snippets.SizeCatalog;

internal sealed record Metadata(long? PhysicalBytes, string? LinkKey, long Attributes, string AttributeNames,
    string CreatedUtc, string ModifiedUtc, string? OwnerId, string? OwnerName, string? GroupId, string? Permissions,
    string? Error)
{
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.Ordinal);

    [SupportedOSPlatform("windows")]
    private static string Resolve(SecurityIdentifier sid)
    {
        try { return ((NTAccount)sid.Translate(typeof(NTAccount))).Value; }
        catch (IdentityNotMappedException) { return sid.Value; }
        catch (SystemException) { return sid.Value; }
    }

    /// <summary>Reads available file metadata and records ownership failures without aborting enumeration.</summary>
    /// <remarks>2027-01-01. TR-SIZECATALOG-SCAN-001 / ac-scan-tr. Windows ACL lookup can report sharing violations as InvalidOperationException.</remarks>
    public static Metadata Read(FileSystemInfo item)
    {
        long? allocated = null;
        string? link = null, owner = null, name = null, group = null, mode = null, error = null;
        if (item is FileInfo)
        {
            try
            {
                (allocated, link) = Allocation.Read(item.FullName);
                if (allocated == null) error = "Allocation: filesystem did not report allocated blocks.";
            }
            catch (IOException ex) { error = "Allocation: " + ex.Message; }
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Group;
                FileSystemSecurity acl = item is DirectoryInfo directory
                    ? directory.GetAccessControl(sections) : ((FileInfo)item).GetAccessControl(sections);
                var sid = (SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier))!;
                owner = sid.Value;
                group = acl.GetGroup(typeof(SecurityIdentifier))?.Value;
                if (!Names.TryGetValue(owner, out name))
                    name = Names.GetOrAdd(owner, Resolve(sid));
            }
            else
            {
                mode = Convert.ToString((int)item.UnixFileMode, 8);
                var stat = Allocation.Metadata(item.FullName);
                if ((stat.Mask & Allocation.OwnerMask) != Allocation.OwnerMask)
                    throw new IOException("Missing ownership metadata.");
                owner = stat.User.ToString(CultureInfo.InvariantCulture);
                group = stat.Group.ToString(CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception ||
            (OperatingSystem.IsWindows() && ex is InvalidOperationException))
        {
            error = (error == null ? "" : error + "; ") + "Ownership: " + ex.Message;
        }
        return new(allocated, link, (long)item.Attributes, item.Attributes.ToString(),
            item.CreationTimeUtc.ToString("O", CultureInfo.InvariantCulture),
            item.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture), owner, name, group, mode, error);
    }
}
