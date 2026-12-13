namespace PicHarbor.Server.Configuration;

public sealed class LibraryRootConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

public sealed class ServerOptions
{
    public const string SectionName = "PicHarbor";
    public const string ModeLocal = "local";
    public const string ModeServer = "server";

    /// <summary>
    /// "local" binds 127.0.0.1 (default). "server" binds 0.0.0.0 and requires a configured PasswordHash.
    /// </summary>
    public string BindMode { get; set; } = ModeLocal;

    public int Port { get; set; } = 5080;

    /// <summary>
    /// PBKDF2-SHA256 password hash (<c>pbkdf2-sha256$&lt;iter&gt;$&lt;salt-b64&gt;$&lt;hash-b64&gt;</c>).
    /// Configure via environment variable <c>PicHarbor__PasswordHash</c> or local config; never commit plaintext.
    /// </summary>
    public string PasswordHash { get; set; } = "";

    public int SessionTtlHours { get; set; } = 24;

    /// <summary>
    /// Directory for atomic on-disk thumbnail cache files. Defaults to a subdirectory of the OS temp dir.
    /// </summary>
    public string ThumbnailCacheDir { get; set; } = "";

    /// <summary>
    /// Maximum on-disk size in bytes for the H.264 compatibility transcode cache (default 2 GiB).
    /// </summary>
    public long TranscodeCacheMaxBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Directory for persisted server-local settings (e.g. first-run password hash).
    /// Defaults to a <c>PicHarbor/server</c> folder under the OS local application data directory.
    /// </summary>
    public string DataDir { get; set; } = "";

    /// <summary>
    /// Optional override for the modules storage directory. Defaults to <c>&lt;DataDir&gt;/modules</c>.
    /// </summary>
    public string ModulesDir { get; set; } = "";

    /// <summary>
    /// Optional path to a JSON file listing additional trusted module public keys (for local dev/test harnesses).
    /// Empty in production so only the official <c>picharbor-2026</c> key is trusted.
    /// </summary>
    public string ModuleAdditionalTrustedKeysPath { get; set; } = "";

    public List<LibraryRootConfig> Libraries { get; set; } = new();

    public bool IsWideBind => string.Equals(BindMode, ModeServer, StringComparison.OrdinalIgnoreCase);

    public string ResolveBindHost() => IsWideBind ? "0.0.0.0" : "127.0.0.1";

    public string ResolveDataDir() =>
        string.IsNullOrWhiteSpace(DataDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicHarbor", "server")
            : Path.GetFullPath(DataDir);

    public string ResolveModulesDir() =>
        string.IsNullOrWhiteSpace(ModulesDir)
            ? Path.Combine(ResolveDataDir(), "modules")
            : Path.GetFullPath(ModulesDir);
}
