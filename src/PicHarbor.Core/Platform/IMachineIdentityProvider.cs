using System.Security.Cryptography;
using System.Text;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Platform abstraction providing a stable, hashed identifier for the current machine (used for cross-computer writer leases).
/// </summary>
public interface IMachineIdentityProvider
{
    /// <summary>
    /// Returns a deterministic SHA-256 hex digest identifying this host machine.
    /// </summary>
    /// <returns>Uppercase hexadecimal SHA-256 hash string.</returns>
    string GetMachineIdentityHash();
}

/// <summary>
/// Unix/non-Windows machine identity provider using <c>/etc/machine-id</c> (with hostname fallback).
/// </summary>
public sealed class UnixMachineIdentityProvider : IMachineIdentityProvider
{
    private static readonly string[] MachineIdPaths =
    [
        "/etc/machine-id",
        "/var/lib/dbus/machine-id",
    ];

    /// <inheritdoc />
    public string GetMachineIdentityHash()
    {
        string identity = Environment.MachineName;

        foreach (string path in MachineIdPaths)
        {
            try
            {
                if (File.Exists(path))
                {
                    string candidate = File.ReadAllText(path).Trim();
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        identity = candidate;
                        break;
                    }
                }
            }
            catch
            {
                // Fall back to next source or hostname.
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}
