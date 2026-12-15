using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Windows ACL enforcer granting full control exclusively to the current user and <c>LOCAL SYSTEM</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSecureDirectoryEnforcer : ISecureDirectoryEnforcer
{
    /// <inheritdoc />
    public void RestrictToCurrentUser(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier sid in new[] { identity.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
        {
            acl.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        new DirectoryInfo(directory).SetAccessControl(acl);
    }
}
