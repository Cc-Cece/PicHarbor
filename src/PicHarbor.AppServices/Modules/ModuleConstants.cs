namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Shared constants for the PicHarbor Module Framework v1.
/// </summary>
public static class ModuleConstants
{
    /// <summary>Current host module API version (major.minor).</summary>
    public const string HostApiVersion = "1.0";

    /// <summary>Current JSON-RPC module protocol version (major.minor).</summary>
    public const string ProtocolVersion = "1.0";

    /// <summary>Supported manifest schema version.</summary>
    public const int ManifestSchemaVersion = 1;

    /// <summary>Manifest filename inside a module package root.</summary>
    public const string ManifestFileName = "module.json";

    /// <summary>Official countersignature envelope filename inside a module package root.</summary>
    public const string SignatureFileName = "signature.json";

    /// <summary>
    /// Special entry command token instructing the host to resolve the local Python interpreter
    /// via PicHarbor's runtime locator (or system PATH fallback).
    /// </summary>
    public const string PythonCommandToken = "@python";

    /// <summary>Maximum allowed manifest file size in bytes (256 KiB).</summary>
    public const int MaxManifestBytes = 256 * 1024;

    /// <summary>Maximum allowed signature envelope payload size in bytes (256 KiB).</summary>
    public const int MaxSignaturePayloadBytes = 256 * 1024;

    /// <summary>Maximum allowed number of entries in a zip module package.</summary>
    public const int MaxArchiveEntries = 512;

    /// <summary>Maximum total uncompressed package size in bytes (64 MiB).</summary>
    public const long MaxPackageUncompressedBytes = 64L * 1024 * 1024;
}

/// <summary>
/// Canonical capability names recognized by the PicHarbor Module Framework.
/// </summary>
public static class ModuleCapabilities
{
    /// <summary>Send structured log records to the host via <c>host.log</c>.</summary>
    public const string Logging = "logging";

    /// <summary>Read the module's persisted settings via <c>host.settings.get</c>.</summary>
    public const string SettingsRead = "settings.read";

    /// <summary>Update the module's persisted settings via <c>host.settings.set</c>.</summary>
    public const string SettingsWrite = "settings.write";

    /// <summary>Report runtime health/status summaries via <c>host.status.report</c>.</summary>
    public const string StatusReport = "status.report";

    /// <summary>Subscribe to host event topics via <c>host.events.subscribe</c>.</summary>
    public const string EventsSubscribe = "events.subscribe";

    /// <summary>Register and serve manifest-declared commands via <c>host.commands.register</c>.</summary>
    public const string CommandsRegister = "commands.register";

    /// <summary>
    /// Network egress capability (declaration &amp; interface only in v1; reserved for future proxy modules).
    /// </summary>
    public const string NetworkEgress = "network.egress";

    /// <summary>All capability names recognized by the v1 manifest validator.</summary>
    public static readonly IReadOnlySet<string> AllKnown = new HashSet<string>(StringComparer.Ordinal)
    {
        Logging,
        SettingsRead,
        SettingsWrite,
        StatusReport,
        EventsSubscribe,
        CommandsRegister,
        NetworkEgress
    };

    /// <summary>Capabilities actively enforceable by the v1 runtime.</summary>
    public static readonly IReadOnlySet<string> ActiveV1 = new HashSet<string>(StringComparer.Ordinal)
    {
        Logging,
        SettingsRead,
        SettingsWrite,
        StatusReport,
        EventsSubscribe,
        CommandsRegister
    };
}

/// <summary>
/// Execution layers reserved in the manifest and handshake schema.
/// v1 executes <see cref="NativeProcess"/>; the other three layers are reserved for future hosts/tiers.
/// </summary>
public static class ModuleExecutionLayers
{
    /// <summary>Declarative UI/workflow specification layer (reserved, not executed in v1).</summary>
    public const string Declarative = "declarative";

    /// <summary>Embedded JavaScript sandbox layer (reserved, not executed in v1).</summary>
    public const string JsSandbox = "js_sandbox";

    /// <summary>Remote server-driven layer (reserved, not executed in v1).</summary>
    public const string RemoteServer = "remote_server";

    /// <summary>Isolated native/external process over JSON-RPC stdio (active in v1).</summary>
    public const string NativeProcess = "native_process";

    /// <summary>All four execution layers recognized by the manifest schema.</summary>
    public static readonly IReadOnlySet<string> AllKnown = new HashSet<string>(StringComparer.Ordinal)
    {
        Declarative,
        JsSandbox,
        RemoteServer,
        NativeProcess
    };

    /// <summary>Execution layers supported by the v1 desktop/server host.</summary>
    public static readonly IReadOnlySet<string> SupportedV1 = new HashSet<string>(StringComparer.Ordinal)
    {
        NativeProcess
    };
}

/// <summary>
/// Publisher trust tiers. PicHarbor does not separate built-in vs external modules;
/// all modules use the same package and protocol mechanism with trust-tier policies.
/// </summary>
public static class ModuleTrustTiers
{
    /// <summary>Officially countersigned PicHarbor module.</summary>
    public const string Official = "official";

    /// <summary>Third-party module (approval workflow/store deferred beyond v1).</summary>
    public const string ThirdParty = "third_party";

    /// <summary>All recognized trust tier values.</summary>
    public static readonly IReadOnlySet<string> AllKnown = new HashSet<string>(StringComparer.Ordinal)
    {
        Official,
        ThirdParty
    };
}

/// <summary>
/// Supported field types for manifest-declared module settings schemas.
/// </summary>
public static class ModuleSettingTypes
{
    /// <summary>UTF-8 string value.</summary>
    public const string String = "string";

    /// <summary>64-bit signed integer value.</summary>
    public const string Integer = "integer";

    /// <summary>Floating-point numeric value.</summary>
    public const string Number = "number";

    /// <summary>Boolean toggle value.</summary>
    public const string Boolean = "boolean";

    /// <summary>Single-choice string from a fixed list of options.</summary>
    public const string Select = "select";

    /// <summary>All recognized setting field types.</summary>
    public static readonly IReadOnlySet<string> AllKnown = new HashSet<string>(StringComparer.Ordinal)
    {
        String,
        Integer,
        Number,
        Boolean,
        Select
    };
}

/// <summary>
/// Canonical machine-readable error codes produced by the module framework.
/// </summary>
public static class ModuleErrorCodes
{
    /// <summary>Package does not contain <c>module.json</c>.</summary>
    public const string ManifestMissing = "MODULE_MANIFEST_MISSING";

    /// <summary>Manifest failed JSON parsing or schema validation.</summary>
    public const string ManifestInvalid = "MODULE_MANIFEST_INVALID";

    /// <summary>Module requires a newer or incompatible host API version.</summary>
    public const string IncompatibleHostApi = "MODULE_INCOMPATIBLE_HOST_API";

    /// <summary>Module targets an execution layer not implemented by this host.</summary>
    public const string UnsupportedExecutionLayer = "MODULE_UNSUPPORTED_EXECUTION_LAYER";

    /// <summary>Package is missing <c>signature.json</c>.</summary>
    public const string SignatureMissing = "MODULE_SIGNATURE_MISSING";

    /// <summary>Signature envelope references an untrusted or unknown key ID.</summary>
    public const string SignatureKey = "MODULE_SIGNATURE_KEY";

    /// <summary>Signature envelope or DER ECDSA signature is malformed.</summary>
    public const string SignatureFormat = "MODULE_SIGNATURE_FORMAT";

    /// <summary>ECDSA signature verification failed.</summary>
    public const string SignatureInvalid = "MODULE_SIGNATURE_INVALID";

    /// <summary>Signed payload metadata does not match the package manifest.</summary>
    public const string SignaturePayloadMismatch = "MODULE_SIGNATURE_PAYLOAD_MISMATCH";

    /// <summary>Package file digests do not match the signed file manifest.</summary>
    public const string PackageIntegrityFailed = "MODULE_PACKAGE_INTEGRITY_FAILED";

    /// <summary>Third-party modules cannot be installed in v1 (official signature gate).</summary>
    public const string ThirdPartyNotSupported = "MODULE_THIRD_PARTY_NOT_SUPPORTED";

    /// <summary>Module ID or version is blocked by the local blacklist.</summary>
    public const string ModuleBlacklisted = "MODULE_BLACKLISTED";

    /// <summary>Requested module is not installed.</summary>
    public const string ModuleNotFound = "MODULE_NOT_FOUND";

    /// <summary>Module is already installed.</summary>
    public const string ModuleAlreadyInstalled = "MODULE_ALREADY_INSTALLED";

    /// <summary>Operation requires the module to be running.</summary>
    public const string ModuleNotRunning = "MODULE_NOT_RUNNING";

    /// <summary>Module attempted to invoke a host API without the required capability.</summary>
    public const string CapabilityDenied = "MODULE_CAPABILITY_DENIED";

    /// <summary>Capability is declared/reserved but not implemented in this host version.</summary>
    public const string CapabilityNotImplemented = "MODULE_CAPABILITY_NOT_IMPLEMENTED";

    /// <summary>Settings values failed schema validation.</summary>
    public const string SettingsInvalid = "MODULE_SETTINGS_INVALID";

    /// <summary>Module process failed the JSON-RPC initialize/start handshake.</summary>
    public const string HandshakeFailed = "MODULE_HANDSHAKE_FAILED";

    /// <summary>Module command invocation failed or command is not declared.</summary>
    public const string CommandFailed = "MODULE_COMMAND_FAILED";

    /// <summary>Zip archive or package source path is invalid or unsafe.</summary>
    public const string ArchiveInvalid = "MODULE_ARCHIVE_INVALID";

    /// <summary>Failed to start the isolated module process.</summary>
    public const string ProcessStartFailed = "MODULE_PROCESS_START_FAILED";
}
