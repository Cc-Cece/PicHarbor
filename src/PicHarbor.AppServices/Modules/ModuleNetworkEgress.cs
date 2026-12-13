using System.Text.Json.Serialization;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Declarative network egress metadata inside <c>module.json</c> for modules that request
/// the <see cref="ModuleCapabilities.NetworkEgress"/> capability (for example, a future proxy module).
/// In v1, only the declaration schema and host-side provider interface are defined; egress traffic
/// routing itself is intentionally not implemented in this round.
/// </summary>
public sealed class ModuleNetworkEgressDeclaration
{
    /// <summary>Supported egress protocol kinds (e.g. <c>http</c>, <c>https</c>, <c>socks5</c>).</summary>
    [JsonPropertyName("protocols")]
    public List<string> Protocols { get; init; } = [];

    /// <summary>Optional hostnames or CIDR patterns the module intends to contact.</summary>
    [JsonPropertyName("allowedHosts")]
    public List<string> AllowedHosts { get; init; } = [];

    /// <summary>Optional human-readable or localized justification key for user review.</summary>
    [JsonPropertyName("reasonKey")]
    public string? ReasonKey { get; init; }

    /// <summary>Validates the egress declaration fields.</summary>
    public void Validate()
    {
        HashSet<string> allowedProtocols = new(StringComparer.OrdinalIgnoreCase)
        {
            "http",
            "https",
            "socks5",
            "tcp"
        };

        foreach (string protocol in Protocols)
        {
            if (string.IsNullOrWhiteSpace(protocol) || !allowedProtocols.Contains(protocol))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Unsupported networkEgress protocol '{protocol}'.");
            }
        }
    }
}

/// <summary>
/// Request descriptor submitted by a module (or host integration) when negotiating a network egress channel.
/// </summary>
public sealed record ModuleEgressRequest(
    string ModuleId,
    string Protocol,
    string TargetHost,
    int TargetPort);

/// <summary>
/// Outcome of an egress policy evaluation returned by <see cref="IModuleNetworkEgressProvider"/>.
/// </summary>
public sealed record ModuleEgressGrant(
    bool Granted,
    string? ErrorCode = null,
    string? Message = null,
    Uri? ProxyEndpoint = null);

/// <summary>
/// Extension interface reserved for future network egress / proxy modules.
/// The v1 module framework defines this contract without shipping an egress engine.
/// </summary>
public interface IModuleNetworkEgressProvider
{
    /// <summary>Indicates whether an actual egress implementation is available on this host.</summary>
    bool IsImplemented { get; }

    /// <summary>Evaluates or provisions an egress grant for the specified module.</summary>
    Task<ModuleEgressGrant> RequestEgressAsync(
        ModuleManifest manifest,
        ModuleEgressRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Default v1 stub for <see cref="IModuleNetworkEgressProvider"/> that explicitly reports
/// <see cref="ModuleErrorCodes.CapabilityNotImplemented"/>.
/// </summary>
public sealed class NotImplementedModuleNetworkEgressProvider : IModuleNetworkEgressProvider
{
    /// <inheritdoc />
    public bool IsImplemented => false;

    /// <inheritdoc />
    public Task<ModuleEgressGrant> RequestEgressAsync(
        ModuleManifest manifest,
        ModuleEgressRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ModuleEgressGrant(
            Granted: false,
            ErrorCode: ModuleErrorCodes.CapabilityNotImplemented,
            Message: "Network egress capability is declared/reserved in module framework v1 and not yet implemented."));
}
