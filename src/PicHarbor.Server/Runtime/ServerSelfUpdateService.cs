using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PicHarbor.Core.Updates;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Runtime;

public sealed record ServerUpdateEnvironment(
    string? ReleasesApiUrl = null,
    string? CurrentRidOverride = null,
    string? CurrentVersionOverride = null,
    string? ExecutablePathOverride = null,
    bool? IsPackagedOverride = null,
    bool AllowCustomDownloadOrigin = false,
    bool EnableStartupAutoCheck = true,
    string[]? StartupArgs = null,
    Func<HttpMessageHandler>? MessageHandlerFactory = null,
    Action<string, IReadOnlyList<string>>? ProcessStarter = null,
    Action? ShutdownTrigger = null);

public sealed record ServerSemVer(Version Core, string? Prerelease) : IComparable<ServerSemVer>
{
    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    public string Normalized =>
        IsPrerelease ? $"{Core.ToString(3)}-{Prerelease}" : Core.ToString(3);

    public static ServerSemVer? TryParse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim();
        int plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0) trimmed = trimmed[..plusIdx];

        Match m = Regex.Match(
            trimmed,
            @"^v?(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?(?:-([0-9A-Za-z.-]+))?$",
            RegexOptions.CultureInvariant);
        if (!m.Success) return null;

        string numeric = string.Join(".", Enumerable.Range(1, 4)
            .Select(i => m.Groups[i].Success ? m.Groups[i].Value : "0"));
        if (!Version.TryParse(numeric, out Version? core)) return null;

        string? pre = m.Groups[5].Success ? m.Groups[5].Value : null;
        return new ServerSemVer(core, pre);
    }

    public int CompareTo(ServerSemVer? other)
    {
        if (other is null) return 1;
        int coreCmp = Core.CompareTo(other.Core);
        if (coreCmp != 0) return coreCmp;

        if (!IsPrerelease && !other.IsPrerelease) return 0;
        if (IsPrerelease && !other.IsPrerelease) return -1; // prerelease < stable
        if (!IsPrerelease && other.IsPrerelease) return 1;

        string[] aParts = Prerelease!.Split('.');
        string[] bParts = other.Prerelease!.Split('.');
        int len = Math.Min(aParts.Length, bParts.Length);
        for (int i = 0; i < len; i++)
        {
            int c = CompareIdentifier(aParts[i], bParts[i]);
            if (c != 0) return c;
        }
        return aParts.Length.CompareTo(bParts.Length);
    }

    private static int CompareIdentifier(string a, string b)
    {
        if (int.TryParse(a, out int ai) && int.TryParse(b, out int bi))
        {
            return ai.CompareTo(bi);
        }

        Match am = Regex.Match(a, @"^([A-Za-z]+)(\d+)$");
        Match bm = Regex.Match(b, @"^([A-Za-z]+)(\d+)$");
        if (am.Success && bm.Success)
        {
            int prefixCmp = StringComparer.OrdinalIgnoreCase.Compare(am.Groups[1].Value, bm.Groups[1].Value);
            if (prefixCmp != 0) return prefixCmp;
            if (int.TryParse(am.Groups[2].Value, out int an) && int.TryParse(bm.Groups[2].Value, out int bn))
            {
                return an.CompareTo(bn);
            }
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a, b);
    }
}

public sealed record ServerReleaseCandidate(
    string Tag,
    ServerSemVer SemVer,
    string AssetName,
    Uri DownloadUrl,
    Uri ChecksumUrl,
    long AssetSize,
    string ReleasePageUrl,
    bool IsPrerelease = false);

public sealed record ServerUpdateStatusDto(
    string CurrentVersion,
    string CurrentRid,
    bool IsPackaged,
    string Status,
    bool ServerPublished,
    bool HasUpdate,
    bool IsSkipped,
    bool ShowBadge,
    string? LatestVersion,
    string? LatestTag,
    string? SkippedVersion,
    string? AssetName,
    string? AssetDownloadUrl,
    long AssetSize,
    string ReleaseUrl,
    string DownloadState,
    long DownloadedBytes,
    long TotalBytes,
    double DownloadPercent,
    string? StagedVersion,
    bool HasRollbackBackup,
    bool RateLimited,
    string? Error,
    DateTimeOffset? CheckedAtUtc);

/// <summary>
/// Server-owned self-update service: discovers the latest GitHub Release containing
/// <c>PicHarbor.Server-&lt;rid&gt;[.exe]</c> + <c>.sha256</c>, verifies size &amp; SHA-256,
/// and performs safe <c>.bak</c> rename + restart replacement.
/// </summary>
public sealed class ServerSelfUpdateService
{
    public const string DefaultReleasesApiUrl =
        "https://api.github.com/repos/" + ReleaseUpdate.Repository + "/releases?per_page=20";
    public const string DefaultReleasesPageUrl =
        "https://github.com/" + ReleaseUpdate.Repository + "/releases";

    private readonly ServerOptions options;
    private readonly ServerSettingsStore settingsStore;
    private readonly ServerUpdateEnvironment env;
    private readonly IHostApplicationLifetime? lifetime;
    private readonly ILogger<ServerSelfUpdateService>? logger;
    private readonly object sync = new();

    private ServerReleaseCandidate? latestCandidate;
    private bool hasChecked;
    private bool serverPublished;
    private bool rateLimited;
    private string? checkError;
    private DateTimeOffset? checkedAtUtc;

    private string downloadState = "idle"; // idle | downloading | verifying | ready | error | restarting
    private long downloadedBytes;
    private long totalBytes;
    private double downloadPercent;
    private string? stagedPath;
    private string? stagedVersion;
    private string? downloadError;
    private CancellationTokenSource? downloadCts;

    public ServerSelfUpdateService(
        ServerOptions options,
        ServerSettingsStore settingsStore,
        ServerUpdateEnvironment? env = null,
        IHostApplicationLifetime? lifetime = null,
        ILogger<ServerSelfUpdateService>? logger = null)
    {
        this.options = options;
        this.settingsStore = settingsStore;
        this.env = env ?? new ServerUpdateEnvironment();
        this.lifetime = lifetime;
        this.logger = logger;
    }

    public string CurrentRid => env.CurrentRidOverride ?? ResolveCurrentRid();

    public string CurrentVersionString =>
        env.CurrentVersionOverride ?? ResolveAssemblyVersionString();

    public static string ResolveAssemblyVersionString()
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        string? infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (ServerSemVer.TryParse(infoVer) is { } parsedInfo)
        {
            return parsedInfo.Normalized;
        }
        return asm.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    public string ExecutablePath => env.ExecutablePathOverride ?? Environment.ProcessPath ?? "";

    public bool IsPackaged => env.IsPackagedOverride ?? DetectIsPackaged(ExecutablePath);

    public static string ResolveCurrentRid()
    {
        bool arm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        if (OperatingSystem.IsWindows()) return arm64 ? "win-arm64" : "win-x64";
        if (OperatingSystem.IsMacOS()) return arm64 ? "osx-arm64" : "osx-x64";
        return arm64 ? "linux-arm64" : "linux-x64";
    }

    public static string ExpectedAssetName(string rid) =>
        rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase)
            ? $"PicHarbor.Server-{rid}.exe"
            : $"PicHarbor.Server-{rid}";

    public static bool DetectIsPackaged(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
        {
            return false;
        }

        string fileName = Path.GetFileNameWithoutExtension(processPath);
        if (fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("testhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Single-file published Server has no sibling PicHarbor.Server.dll next to the executable.
        string? dir = Path.GetDirectoryName(processPath);
        if (string.IsNullOrWhiteSpace(dir)) return false;
        return !File.Exists(Path.Combine(dir, "PicHarbor.Server.dll"));
    }

    public ServerUpdateStatusDto GetStatus()
    {
        lock (sync)
        {
            return BuildStatusLocked();
        }
    }

    public async Task<ServerUpdateStatusDto> CheckAsync(bool isAuto, CancellationToken ct)
    {
        string rid = CurrentRid;
        string expectedAsset = ExpectedAssetName(rid);
        string apiUrl = env.ReleasesApiUrl ?? DefaultReleasesApiUrl;

        try
        {
            using HttpClient http = CreateHttpClient(TimeSpan.FromSeconds(12));
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.UserAgent.ParseAdd("PicHarbor-Server-Updater/1.0");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
            {
                // Do not retry-storm GitHub rate limits.
                lock (sync)
                {
                    hasChecked = true;
                    rateLimited = true;
                    checkedAtUtc = DateTimeOffset.UtcNow;
                    checkError = isAuto ? null : $"HTTP {(int)resp.StatusCode}";
                    return BuildStatusLocked();
                }
            }

            if (!resp.IsSuccessStatusCode)
            {
                lock (sync)
                {
                    hasChecked = true;
                    rateLimited = false;
                    checkedAtUtc = DateTimeOffset.UtcNow;
                    checkError = isAuto ? null : $"HTTP {(int)resp.StatusCode}";
                    return BuildStatusLocked();
                }
            }

            string jsonText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(jsonText);
            bool includePrerelease = ServerSemVer.TryParse(CurrentVersionString)?.IsPrerelease == true;
            ServerReleaseCandidate? found = FindLatestServerRelease(
                doc.RootElement,
                expectedAsset,
                env.AllowCustomDownloadOrigin,
                includePrerelease);

            lock (sync)
            {
                hasChecked = true;
                rateLimited = false;
                checkError = null;
                checkedAtUtc = DateTimeOffset.UtcNow;
                latestCandidate = found;
                serverPublished = found is not null;
                return BuildStatusLocked();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Server update check failed (auto={IsAuto}).", isAuto);
            lock (sync)
            {
                hasChecked = true;
                rateLimited = false;
                checkedAtUtc = DateTimeOffset.UtcNow;
                checkError = isAuto ? null : ex.Message;
                return BuildStatusLocked();
            }
        }
    }

    public ServerUpdateStatusDto SkipVersion(string? version)
    {
        string? normalized = string.IsNullOrWhiteSpace(version) ? null : version.Trim().TrimStart('v', 'V');
        settingsStore.UpdateServerOnly(cur => cur with { SkippedUpdateVersion = normalized });
        lock (sync)
        {
            return BuildStatusLocked();
        }
    }

    public async Task<ServerUpdateStatusDto> StartDownloadAsync(CancellationToken ct)
    {
        ServerReleaseCandidate? candidate;
        lock (sync)
        {
            if (downloadState is "downloading" or "verifying")
            {
                return BuildStatusLocked();
            }
            candidate = latestCandidate;
        }

        if (candidate is null)
        {
            await CheckAsync(isAuto: false, ct).ConfigureAwait(false);
            lock (sync)
            {
                candidate = latestCandidate;
            }
        }

        ServerSemVer? curVer = ServerSemVer.TryParse(CurrentVersionString);
        if (candidate is null || curVer is null || candidate.SemVer.CompareTo(curVer) <= 0)
        {
            lock (sync)
            {
                downloadState = "idle";
                downloadError = null;
                return BuildStatusLocked();
            }
        }

        CancellationTokenSource cts;
        lock (sync)
        {
            downloadCts?.Cancel();
            downloadCts?.Dispose();
            downloadCts = new CancellationTokenSource();
            cts = downloadCts;
            downloadState = "downloading";
            downloadedBytes = 0;
            totalBytes = candidate.AssetSize;
            downloadPercent = 0;
            downloadError = null;
            stagedPath = null;
            stagedVersion = null;
        }

        _ = Task.Run(() => DownloadAndVerifyCoreAsync(candidate, cts.Token));
        lock (sync)
        {
            return BuildStatusLocked();
        }
    }

    public async Task<ServerUpdateStatusDto> DownloadAndVerifySynchronousForTestAsync(CancellationToken ct)
    {
        ServerReleaseCandidate? candidate;
        lock (sync)
        {
            candidate = latestCandidate;
        }

        if (candidate is null)
        {
            await CheckAsync(isAuto: false, ct).ConfigureAwait(false);
            lock (sync)
            {
                candidate = latestCandidate;
            }
        }

        if (candidate is null)
        {
            return GetStatus();
        }

        lock (sync)
        {
            downloadState = "downloading";
            downloadedBytes = 0;
            totalBytes = candidate.AssetSize;
            downloadPercent = 0;
            downloadError = null;
            stagedPath = null;
            stagedVersion = null;
        }

        await DownloadAndVerifyCoreAsync(candidate, ct).ConfigureAwait(false);
        return GetStatus();
    }

    public (bool Ok, string? ErrorCode, string? Message, ServerUpdateStatusDto Status) ApplyAndRestart()
    {
        if (!IsPackaged)
        {
            return (false, "UPDATE_DEV_BUILD_UNSUPPORTED",
                "Self-update replacement is disabled in development builds. Download the published executable manually.",
                GetStatus());
        }

        string? readyStagedPath;
        string? targetVersion;
        lock (sync)
        {
            if (downloadState != "ready" || string.IsNullOrWhiteSpace(stagedPath) || !File.Exists(stagedPath))
            {
                return (false, "UPDATE_NOT_READY", "No verified update binary is ready to install.", BuildStatusLocked());
            }

            readyStagedPath = stagedPath;
            targetVersion = stagedVersion;
            downloadState = "restarting";
        }

        string targetExe = ExecutablePath;
        if (string.IsNullOrWhiteSpace(targetExe))
        {
            lock (sync) { downloadState = "error"; downloadError = "Unable to resolve current executable path."; }
            return (false, "UPDATE_INSTALL_FAILED", "Unable to resolve current executable path.", GetStatus());
        }

        string bakPath = targetExe + ".bak";
        bool movedOldToBak = false;

        try
        {
            if (File.Exists(targetExe))
            {
                // On Windows, a running executable can be renamed to .bak; on Unix, rename atomically replaces the link.
                File.Move(targetExe, bakPath, overwrite: true);
                movedOldToBak = true;
            }

            File.Move(readyStagedPath, targetExe, overwrite: true);

            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(
                        targetExe,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch
                {
                    // Best-effort on filesystems without POSIX mode bits.
                }
            }

            SyncAutostartInstalledCopyIfEnabled(targetExe);
        }
        catch (Exception ex)
        {
            if (movedOldToBak && File.Exists(bakPath) && !File.Exists(targetExe))
            {
                try { File.Move(bakPath, targetExe, overwrite: true); } catch { }
            }

            lock (sync)
            {
                downloadState = "error";
                downloadError = ex.Message;
            }
            return (false, "UPDATE_INSTALL_FAILED", ex.Message, GetStatus());
        }

        // Clear skipped version now that user installed the update.
        settingsStore.UpdateServerOnly(cur => cur with { SkippedUpdateVersion = null });

        IReadOnlyList<string> restartArgs = BuildRestartArguments(
            env.StartupArgs ?? Environment.GetCommandLineArgs().Skip(1).ToArray(),
            CurrentVersionString,
            options);

        ScheduleGracefulRestart(targetExe, restartArgs);

        return (true, null, $"Restarting to version {targetVersion}", GetStatus());
    }

    public static IReadOnlyList<string> BuildRestartArguments(
        string[] originalArgs,
        string previousVersion,
        ServerOptions options)
    {
        var result = new List<string>();
        bool hasPort = false;
        bool hasDataDir = false;

        for (int i = 0; i < originalArgs.Length; i++)
        {
            string arg = originalArgs[i];
            if (arg.Equals("--updated-from", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < originalArgs.Length) i++;
                continue;
            }
            if (arg.StartsWith("--updated-from=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
            {
                hasPort = true;
            }
            if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                hasDataDir = true;
            }
            result.Add(arg);
        }

        if (!hasPort && options.Port > 0)
        {
            result.Add("--port");
            result.Add(options.Port.ToString());
        }

        if (!hasDataDir && !string.IsNullOrWhiteSpace(options.DataDir))
        {
            result.Add("--data-dir");
            result.Add(options.DataDir);
        }

        result.Add("--updated-from");
        result.Add(previousVersion);
        return result;
    }

    public static ServerReleaseCandidate? FindLatestServerRelease(
        JsonElement root,
        string expectedAssetName,
        bool allowCustomDownloadOrigin = false,
        bool includePrerelease = false)
    {
        IEnumerable<JsonElement> releases = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray()
            : root.ValueKind == JsonValueKind.Object ? [root] : [];

        string expectedChecksumName = expectedAssetName + ".sha256";
        ServerReleaseCandidate? best = null;

        foreach (JsonElement rel in releases)
        {
            if (rel.ValueKind != JsonValueKind.Object) continue;
            if (rel.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True) continue;
            bool relPrerelease = rel.TryGetProperty("prerelease", out JsonElement preEl) && preEl.ValueKind == JsonValueKind.True;
            if (!includePrerelease && relPrerelease) continue;

            string? tag = rel.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
            ServerSemVer? semVer = ServerSemVer.TryParse(tag);
            if (string.IsNullOrWhiteSpace(tag) || semVer is null) continue;
            if (!includePrerelease && semVer.IsPrerelease) continue;

            if (!rel.TryGetProperty("assets", out JsonElement assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            JsonElement? exeAsset = null;
            JsonElement? shaAsset = null;
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
                if (string.Equals(name, expectedAssetName, StringComparison.Ordinal))
                {
                    exeAsset = asset;
                }
                else if (string.Equals(name, expectedChecksumName, StringComparison.Ordinal))
                {
                    shaAsset = asset;
                }
            }

            if (exeAsset is null || shaAsset is null) continue;

            if (!TryValidateAssetUrl(exeAsset.Value, tag, allowCustomDownloadOrigin, out Uri? exeUrl)
                || !TryValidateAssetUrl(shaAsset.Value, tag, allowCustomDownloadOrigin, out Uri? shaUrl))
            {
                continue;
            }

            long size = exeAsset.Value.TryGetProperty("size", out JsonElement sizeEl) && sizeEl.TryGetInt64(out long s) ? s : 0;
            if (size <= 0 || size > 2L * 1024 * 1024 * 1024) continue;

            string releasePageUrl = rel.TryGetProperty("html_url", out JsonElement htmlEl) && !string.IsNullOrWhiteSpace(htmlEl.GetString())
                ? htmlEl.GetString()!
                : DefaultReleasesPageUrl;

            var candidate = new ServerReleaseCandidate(
                tag,
                semVer,
                expectedAssetName,
                exeUrl!,
                shaUrl!,
                size,
                releasePageUrl,
                relPrerelease || semVer.IsPrerelease);
            if (best is null || candidate.SemVer.CompareTo(best.SemVer) > 0)
            {
                best = candidate;
            }
        }

        return best;
    }

    public static string ParseAssetChecksum(string text, string expectedAssetName)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("Empty SHA-256 attachment.");
        }

        string escaped = Regex.Escape(expectedAssetName);
        foreach (string rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Match named = Regex.Match(rawLine, $@"\A([a-fA-F0-9]{{64}})\s+\*?{escaped}\z");
            if (named.Success)
            {
                return named.Groups[1].Value.ToLowerInvariant();
            }

            Match bare = Regex.Match(rawLine, @"\A([a-fA-F0-9]{64})\z");
            if (bare.Success)
            {
                return bare.Groups[1].Value.ToLowerInvariant();
            }
        }

        throw new InvalidDataException($"Invalid SHA-256 attachment for {expectedAssetName}.");
    }

    private static bool TryValidateAssetUrl(JsonElement asset, string tag, bool allowCustomOrigin, out Uri? uri)
    {
        uri = null;
        string? raw = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) ? urlEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (allowCustomOrigin && (parsed.Scheme == "http" || parsed.Scheme == "https"))
        {
            uri = parsed;
            return true;
        }

        string prefix = $"/{ReleaseUpdate.Repository}/releases/download/{Uri.EscapeDataString(tag)}/";
        if (parsed.Scheme != "https"
            || !parsed.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !parsed.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private async Task DownloadAndVerifyCoreAsync(ServerReleaseCandidate candidate, CancellationToken ct)
    {
        string updatesDir = Path.Combine(options.ResolveDataDir(), "updates");
        Directory.CreateDirectory(updatesDir);
        string tempPath = Path.Combine(updatesDir, $"{candidate.AssetName}.{candidate.Tag}.{Guid.NewGuid():N}.staging");

        try
        {
            using HttpClient http = CreateHttpClient(TimeSpan.FromMinutes(10));
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PicHarbor-Server-Updater/1.0");

            string checksumText = await http.GetStringAsync(candidate.ChecksumUrl, ct).ConfigureAwait(false);
            string expectedHash = ParseAssetChecksum(checksumText, candidate.AssetName);

            using HttpResponseMessage resp = await http.GetAsync(candidate.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using (Stream input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    received += read;
                    if (received > candidate.AssetSize)
                    {
                        throw new InvalidDataException("Downloaded update exceeds expected size.");
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    lock (sync)
                    {
                        downloadedBytes = received;
                        totalBytes = candidate.AssetSize;
                        downloadPercent = candidate.AssetSize > 0
                            ? Math.Round(received * 100.0 / candidate.AssetSize, 1)
                            : 0;
                    }
                }

                if (received != candidate.AssetSize)
                {
                    throw new InvalidDataException("Incomplete update download.");
                }
            }

            lock (sync)
            {
                downloadState = "verifying";
                downloadPercent = 100;
            }

            await using (var verifyStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (verifyStream.Length != candidate.AssetSize)
                {
                    throw new InvalidDataException("Update size mismatch.");
                }

                byte[] actualHash = await SHA256.HashDataAsync(verifyStream, ct).ConfigureAwait(false);
                if (!Convert.ToHexString(actualHash).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Update SHA-256 mismatch.");
                }
            }

            if (OperatingSystem.IsWindows())
            {
                string? embeddedProductVer = FileVersionInfo.GetVersionInfo(tempPath).ProductVersion;
                ServerSemVer? parsedEmbedded = ServerSemVer.TryParse(embeddedProductVer);
                if (parsedEmbedded is not null && parsedEmbedded.CompareTo(candidate.SemVer) != 0)
                {
                    throw new InvalidDataException($"Update executable version mismatch ({parsedEmbedded.Normalized} != {candidate.SemVer.Normalized}).");
                }
            }

            lock (sync)
            {
                stagedPath = tempPath;
                stagedVersion = candidate.SemVer.Normalized;
                downloadState = "ready";
                downloadPercent = 100;
                downloadError = null;
            }
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                lock (sync) { downloadState = "idle"; }
                return;
            }

            logger?.LogWarning(ex, "Server update download/verify failed for {Tag}.", candidate.Tag);
            lock (sync)
            {
                downloadState = "error";
                downloadError = ex.Message;
                stagedPath = null;
                stagedVersion = null;
            }
        }
    }

    private void SyncAutostartInstalledCopyIfEnabled(string updatedExePath)
    {
        try
        {
            bool autostartEnabled = settingsStore.Snapshot().ServerOnly?.AutostartEnabled == true;
            if (!autostartEnabled) return;

            string copyPath = ServerLaunchManager.ResolveInstalledExecutablePath();
            if (string.Equals(Path.GetFullPath(updatedExePath), Path.GetFullPath(copyPath), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(copyPath)!);
            if (File.Exists(copyPath))
            {
                File.Copy(copyPath, copyPath + ".bak", overwrite: true);
            }
            File.Copy(updatedExePath, copyPath, overwrite: true);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to sync autostart installed copy after self-update.");
        }
    }

    private void ScheduleGracefulRestart(string targetExe, IReadOnlyList<string> restartArgs)
    {
        void SpawnNewProcess()
        {
            if (env.ProcessStarter is not null)
            {
                env.ProcessStarter(targetExe, restartArgs);
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = targetExe,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in restartArgs)
            {
                psi.ArgumentList.Add(arg);
            }
            Process.Start(psi);
        }

        if (env.ShutdownTrigger is not null)
        {
            SpawnNewProcess();
            env.ShutdownTrigger();
            return;
        }

        if (lifetime is not null)
        {
            lifetime.ApplicationStopped.Register(() =>
            {
                try { SpawnNewProcess(); } catch { }
            });
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                lifetime.StopApplication();
            });
        }
        else
        {
            SpawnNewProcess();
        }
    }

    private HttpClient CreateHttpClient(TimeSpan timeout)
    {
        if (env.MessageHandlerFactory is not null)
        {
            return new HttpClient(env.MessageHandlerFactory(), disposeHandler: true) { Timeout = timeout };
        }

        var handler = new HttpClientHandler();
        string? proxy = settingsStore.Snapshot().GooglePhotosProxy;
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(proxy.Trim());
            handler.UseProxy = true;
        }
        return new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
    }

    private ServerUpdateStatusDto BuildStatusLocked()
    {
        string curVerStr = CurrentVersionString;
        ServerSemVer? curVer = ServerSemVer.TryParse(curVerStr);
        string? skipped = settingsStore.Snapshot().ServerOnly?.SkippedUpdateVersion;

        bool hasUpdate = latestCandidate is not null && curVer is not null && latestCandidate.SemVer.CompareTo(curVer) > 0;
        string? latestVerStr = latestCandidate?.SemVer.Normalized;
        bool isSkipped = hasUpdate
            && !string.IsNullOrWhiteSpace(skipped)
            && string.Equals(skipped, latestVerStr, StringComparison.OrdinalIgnoreCase);

        string status = !hasChecked
            ? "unchecked"
            : !string.IsNullOrWhiteSpace(checkError)
                ? "error"
                : !serverPublished
                    ? "up_to_date"
                    : hasUpdate
                        ? (isSkipped ? "skipped" : "update_available")
                        : "up_to_date";

        string exePath = ExecutablePath;
        bool hasBak = (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath + ".bak"))
            || File.Exists(ServerLaunchManager.ResolveInstalledExecutablePath() + ".bak");

        return new ServerUpdateStatusDto(
            CurrentVersion: curVerStr,
            CurrentRid: CurrentRid,
            IsPackaged: IsPackaged,
            Status: status,
            ServerPublished: serverPublished,
            HasUpdate: hasUpdate,
            IsSkipped: isSkipped,
            ShowBadge: hasUpdate && !isSkipped,
            LatestVersion: latestVerStr,
            LatestTag: latestCandidate?.Tag,
            SkippedVersion: skipped,
            AssetName: latestCandidate?.AssetName ?? ExpectedAssetName(CurrentRid),
            AssetDownloadUrl: latestCandidate?.DownloadUrl.ToString(),
            AssetSize: latestCandidate?.AssetSize ?? 0,
            ReleaseUrl: latestCandidate?.ReleasePageUrl ?? DefaultReleasesPageUrl,
            DownloadState: downloadState,
            DownloadedBytes: downloadedBytes,
            TotalBytes: totalBytes,
            DownloadPercent: downloadPercent,
            StagedVersion: stagedVersion,
            HasRollbackBackup: hasBak,
            RateLimited: rateLimited,
            Error: downloadError ?? checkError,
            CheckedAtUtc: checkedAtUtc);
    }
}

/// <summary>Runs one silent background update check shortly after server startup.</summary>
public sealed class ServerUpdateStartupHostedService(
    ServerSelfUpdateService updateService,
    ServerUpdateEnvironment? env = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (env is { EnableStartupAutoCheck: false }) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken).ConfigureAwait(false);
            await updateService.CheckAsync(isAuto: true, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Startup auto-check always fails silently.
        }
    }
}
