using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Windows machine identity provider reading <c>HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMachineIdentityProvider : IMachineIdentityProvider
{
    /// <inheritdoc />
    public string GetMachineIdentityHash()
    {
        string identity = Environment.MachineName;
        using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        identity = key?.GetValue("MachineGuid") as string ?? identity;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}
