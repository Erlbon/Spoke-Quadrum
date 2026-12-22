using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Quadrum.Service;

/// <summary>
/// Keeps ordinary users out of the folders the SYSTEM service runs from and stores its PIN and key in.
/// An owner can always give themselves access again, so ownership counts as much as the access list.
/// </summary>
internal static class ServiceFolderSecurity
{
    public static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    public static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>Gives everything in the folder a new owner and only the access it inherits from the parent folder.</summary>
    public static void ResetToInherited(DirectoryInfo dir, SecurityIdentifier owner)
    {
        const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
        string sddl = $"O:{owner.Value}D:";

        RefuseLink(dir);
        var dirSecurity = new DirectorySecurity();
        dirSecurity.SetSecurityDescriptorSddlForm(sddl, sections);
        dir.SetAccessControl(dirSecurity);

        foreach (var entry in dir.EnumerateFileSystemInfos("*", AllEntries))
        {
            if (entry is DirectoryInfo child)
            {
                ResetToInherited(child, owner);
                continue;
            }
            RefuseLink(entry);
            var fileSecurity = new FileSecurity();
            fileSecurity.SetSecurityDescriptorSddlForm(sddl, sections);
            ((FileInfo)entry).SetAccessControl(fileSecurity);
        }
    }

    /// <summary>True when the folder inherits no access and it and everything in it belong to one of the owners, with no links.</summary>
    public static bool IsPrivateTo(DirectoryInfo dir, params SecurityIdentifier[] owners) =>
        dir.GetAccessControl().AreAccessRulesProtected && TreeBelongsTo(dir, owners);

    private static bool TreeBelongsTo(DirectoryInfo dir, SecurityIdentifier[] owners) =>
        !IsLink(dir)
        && owners.Contains(dir.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))
        && dir.EnumerateFileSystemInfos("*", AllEntries).All(entry => entry is DirectoryInfo child
            ? TreeBelongsTo(child, owners)
            : !IsLink(entry) && owners.Contains(((FileInfo)entry).GetAccessControl().GetOwner(typeof(SecurityIdentifier))));

    // The default options skip hidden and system entries, which would let one go unchecked.
    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private static bool IsLink(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    private static void RefuseLink(FileSystemInfo entry)
    {
        if (IsLink(entry))
            throw new InvalidOperationException($"'{entry.FullName}' is a symlink or junction, which the service folder cannot contain.");
    }
}
