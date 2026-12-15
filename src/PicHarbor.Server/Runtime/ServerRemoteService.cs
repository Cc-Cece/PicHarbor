using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicHarbor.Core.Remote;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;

namespace PicHarbor.Server.Runtime;

public sealed record RemotePolicyHintDto(string Id, string Scope, string Message);

public sealed record RemotePolicyStateDto(
    IReadOnlyList<string> LockedKeys,
    IReadOnlyDictionary<string, RemotePolicyHintDto> Hints);

/// <summary>
/// Server-side coordinator for publisher-signed remote services (sync, startup UI, 60s heartbeat/flush,
/// safe_facts telemetry observe, and 21-key policy resolve/enforcement).
/// Uses an isolated <c>&lt;DataDir&gt;/services/</c> directory and reports <c>host=server</c> / <c>device_class=server</c>.
/// Does not wire remote self-update (handled by <see cref="ServerSelfUpdateService"/>).
/// </summary>
public sealed class ServerRemoteService : IDisposable
{
    public const string DefaultLockedHintMessage = "此设置已由应用配置调整。";

    /// <summary>Exact 21-key policy set aligned with WPF <c>RemoteServices.Keys</c>.</summary>
    public static readonly IReadOnlyList<string> PolicyKeys =
    [
        "CurrentLanguage", "GroupMediaByDevice", "SyncExifToLastWriteTime", "SyncExifToCreationTime",
        "AutoCompleteLivePhotoPair", "AutoCompleteAaeSidecar", "AutoCompleteRawJpg", "ReadTimeoutSeconds",
        "GooglePhotosThreads", "GooglePhotosUnlimitedQuality", "GooglePhotosStorageSaver", "GooglePhotosLiveStrategy",
        "GooglePhotosSkipExistingFilenames", "GooglePhotosTimeoutSeconds", "GooglePhotosAutoRetryAttempts",
        "GooglePhotosRetryDelaySeconds", "PreviewMuted", "AndroidBackupMinFileSizeKb",
        "AndroidBackupIgnoreSmallImages", "AndroidBackupIncludePhotos", "AndroidBackupIncludeVideos"
    ];

    private static readonly HashSet<string> PolicyKeySet = new(PolicyKeys, StringComparer.Ordinal);

    private readonly IRemoteMoreRuntime runtime;
    private readonly ServerOptions options;
    private readonly ServerSettingsStore settingsStore;
    private readonly GooglePhotosCredentialStore credentialStore;
    private readonly LibraryRootRegistry libraryRegistry;
    private readonly string servicesDir;
    private readonly string policyPath;
    private readonly object sync = new();

    private JsonObject policy;
    private JsonObject? pendingStartupUi;
    private bool started;
    private CancellationTokenSource? loopCts;
    private Task? loopTask;

    public ServerRemoteService(
        IRemoteMoreRuntime runtime,
        ServerOptions options,
        ServerSettingsStore settingsStore,
        GooglePhotosCredentialStore credentialStore,
        LibraryRootRegistry libraryRegistry)
    {
        this.runtime = runtime;
        this.options = options;
        this.settingsStore = settingsStore;
        this.credentialStore = credentialStore;
        this.libraryRegistry = libraryRegistry;
        servicesDir = Path.Combine(options.ResolveDataDir(), "services");
        policyPath = Path.Combine(servicesDir, "native-policy.json");
        policy = ReadPolicyFromDisk();
    }

    public string ServicesDirectory => servicesDir;
    public string PolicyFilePath => policyPath;

    public bool IsLocked(string key)
    {
        lock (sync)
        {
            return IsLockedLocked(key);
        }
    }

    public RemotePolicyStateDto GetPolicyState()
    {
        lock (sync)
        {
            var locked = new List<string>();
            if (policy["forced"] is JsonArray forced)
            {
                foreach (JsonNode? item in forced)
                {
                    string? k = item?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(k) && PolicyKeySet.Contains(k) && !locked.Contains(k, StringComparer.Ordinal))
                    {
                        locked.Add(k);
                    }
                }
            }

            var hints = new Dictionary<string, RemotePolicyHintDto>(StringComparer.Ordinal);
            if (policy["hints"] is JsonObject hintsObj)
            {
                string defaultScope = policy["scope"]?.GetValue<string>() ?? "";
                foreach (KeyValuePair<string, JsonNode?> kv in hintsObj)
                {
                    if (kv.Value is JsonObject hObj)
                    {
                        hints[kv.Key] = new RemotePolicyHintDto(
                            Id: hObj["id"]?.GetValue<string>() ?? "",
                            Scope: hObj["scope"]?.GetValue<string>() ?? defaultScope,
                            Message: hObj["message"]?.GetValue<string>() ?? DefaultLockedHintMessage);
                    }
                }
            }

            return new RemotePolicyStateDto(locked, hints);
        }
    }

    public JsonObject? PeekPendingStartupUi()
    {
        lock (sync)
        {
            return pendingStartupUi?.DeepClone().AsObject();
        }
    }

    public void ClearPendingStartupUi()
    {
        lock (sync)
        {
            pendingStartupUi = null;
        }
    }

    /// <summary>
    /// Starts the remote service lifecycle if the server has completed initial setup.
    /// Runs in exact order: sync -> startup (storing pending UI) -> resolve -> initial snapshots -> 60s heartbeat/flush loop.
    /// </summary>
    public async Task StartIfInitializedAsync(CancellationToken ct = default)
    {
        if (!ServerLaunchManager.IsInitialized(options, settingsStore.Snapshot()))
        {
            return;
        }

        lock (sync)
        {
            if (started)
            {
                return;
            }
            started = true;
            loopCts = new CancellationTokenSource();
        }

        try
        {
            await RunStartupSequenceAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Remote wiring failures must never disrupt server operation.
        }

        CancellationToken loopToken;
        lock (sync)
        {
            loopToken = loopCts?.Token ?? CancellationToken.None;
        }

        if (!loopToken.IsCancellationRequested)
        {
            loopTask = Task.Run(() => RunPeriodicLoopAsync(loopToken), CancellationToken.None);
        }
    }

    /// <summary>
    /// Executes the startup sequence synchronously (sync -> startup -> resolve -> initial snapshots).
    /// Exposed internally for deterministic testing.
    /// </summary>
    internal async Task RunStartupSequenceAsync(CancellationToken ct = default)
    {
        await SafeCallAsync("sync", null, ct).ConfigureAwait(false);

        JsonObject startResult = await SafeCallAsync("startup", null, ct).ConfigureAwait(false);
        JsonObject? ui = startResult["ui"] as JsonObject ?? startResult["dialog"] as JsonObject;
        if (ui is not null)
        {
            lock (sync)
            {
                pendingStartupUi = ui.DeepClone().AsObject();
            }
        }

        await ResolveAsync(ct).ConfigureAwait(false);
        await SnapshotFactsAsync(ct).ConfigureAwait(false);
    }

    public async Task ResolveAsync(CancellationToken ct = default)
    {
        try
        {
            PersistedServerSettings snap = settingsStore.Snapshot();
            string scope = credentialStore.GetSnapshot().Email?.Trim() ?? "";
            JsonObject values = BuildCurrentPolicyValues(snap);

            JsonObject result = await SafeCallAsync("resolve", new JsonObject
            {
                ["scope"] = scope,
                ["values"] = values
            }, ct).ConfigureAwait(false);

            if (result["ok"]?.GetValue<bool>() != true)
            {
                return;
            }

            JsonObject cloned = result.DeepClone().AsObject();
            lock (sync)
            {
                policy = cloned;
                SavePolicyToDiskLocked();
            }

            ApplyResolvedValuesToSettings(cloned);
        }
        catch
        {
            // Best-effort resolve.
        }
    }

    public async Task<(bool HadHint, bool Locked, string Message)> ConsumeHintAsync(string key, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key) || !PolicyKeySet.Contains(key))
        {
            return (false, false, DefaultLockedHintMessage);
        }

        string? receipt = null;
        string? scope = null;
        string message = DefaultLockedHintMessage;
        bool hadHint = false;
        bool locked;

        lock (sync)
        {
            locked = IsLockedLocked(key);
            if (policy["hints"] is JsonObject hints && hints[key] is JsonObject hint)
            {
                hadHint = true;
                receipt = hint["id"]?.GetValue<string>() ?? "";
                scope = hint["scope"]?.GetValue<string>() ?? policy["scope"]?.GetValue<string>() ?? "";
                message = hint["message"]?.GetValue<string>() ?? DefaultLockedHintMessage;
                hints.Remove(key);
                SavePolicyToDiskLocked();
            }
        }

        if (hadHint)
        {
            await SafeCallAsync("hint", new JsonObject
            {
                ["scope"] = scope ?? "",
                ["receipt"] = receipt ?? ""
            }, ct).ConfigureAwait(false);
        }

        return (hadHint, locked, message);
    }

    /// <summary>
    /// Validates whether an incoming <see cref="UpdatePreferencesRequest"/> attempts to modify any policy-locked key.
    /// Returns the list of locked policy keys that were attempted.
    /// </summary>
    public IReadOnlyList<string> FindLockedViolations(UpdatePreferencesRequest request, ServerPreferences current)
    {
        var violations = new List<string>();

        void CheckBool(bool? incoming, bool curVal, string policyKey)
        {
            if (incoming.HasValue && incoming.Value != curVal && IsLocked(policyKey))
                violations.Add(policyKey);
        }

        void CheckInt(int? incoming, int curVal, string policyKey)
        {
            if (incoming.HasValue && incoming.Value != curVal && IsLocked(policyKey))
                violations.Add(policyKey);
        }

        CheckBool(request.GroupMediaByDevice, current.GroupMediaByDevice, "GroupMediaByDevice");
        CheckBool(request.SyncExifToLastWriteTime, current.SyncExifToLastWriteTime, "SyncExifToLastWriteTime");
        CheckBool(request.SyncExifToCreationTime, current.SyncExifToCreationTime, "SyncExifToCreationTime");
        CheckBool(request.AutoCompleteLivePair, current.AutoCompleteLivePair, "AutoCompleteLivePhotoPair");
        CheckBool(request.AutoCompleteAaeSidecar, current.AutoCompleteAaeSidecar, "AutoCompleteAaeSidecar");
        CheckBool(request.AutoCompleteRawJpg, current.AutoCompleteRawJpg, "AutoCompleteRawJpg");
        CheckInt(request.ReadTimeoutSeconds, current.ReadTimeoutSeconds, "ReadTimeoutSeconds");
        CheckInt(request.GooglePhotosThreads, current.GooglePhotosThreads, "GooglePhotosThreads");
        CheckInt(request.GooglePhotosTimeoutSeconds, current.GooglePhotosTimeoutSeconds, "GooglePhotosTimeoutSeconds");
        CheckInt(request.GooglePhotosAutoRetryAttempts, current.GooglePhotosAutoRetryAttempts, "GooglePhotosAutoRetryAttempts");
        CheckBool(request.GooglePhotosSkipExistingFilenames, current.GooglePhotosSkipExistingFilenames, "GooglePhotosSkipExistingFilenames");

        if (request.GooglePhotosLiveStrategy is not null
            && !string.Equals(request.GooglePhotosLiveStrategy.Trim(), current.GooglePhotosLiveStrategy, StringComparison.OrdinalIgnoreCase)
            && IsLocked("GooglePhotosLiveStrategy"))
        {
            violations.Add("GooglePhotosLiveStrategy");
        }

        if (request.GooglePhotosQuality is not null
            && !string.Equals(request.GooglePhotosQuality.Trim(), current.GooglePhotosQuality, StringComparison.OrdinalIgnoreCase))
        {
            if (IsLocked("GooglePhotosUnlimitedQuality")) violations.Add("GooglePhotosUnlimitedQuality");
            if (IsLocked("GooglePhotosStorageSaver")) violations.Add("GooglePhotosStorageSaver");
        }

        return violations;
    }

    public Task ObserveAsync(string name, JsonObject fields, string id = "", CancellationToken ct = default) =>
        SafeCallAsync("observe", new JsonObject
        {
            ["name"] = name,
            ["fields"] = fields,
            ["id"] = id
        }, ct);

    public async Task SnapshotFactsAsync(CancellationToken ct = default)
    {
        PersistedServerSettings snap = settingsStore.Snapshot();
        ServerPreferences prefs = snap.Preferences ?? new ServerPreferences();
        string email = credentialStore.GetSnapshot().Email?.Trim() ?? "";

        await ObserveAsync("environment.snapshot", new JsonObject
        {
            ["os_version"] = Environment.OSVersion.Version.ToString(),
            ["abi"] = RuntimeInformation.OSArchitecture.ToString(),
            ["device_class"] = "server",
            ["network"] = NetworkInterface.GetIsNetworkAvailable() ? "connected" : "offline",
            ["language"] = CultureInfo.CurrentUICulture.Name
        }, ct: ct).ConfigureAwait(false);

        string quality = prefs.GooglePhotosQuality?.ToLowerInvariant() switch
        {
            "storagesaver" => "saver",
            "unlimited" => "original_unlimited",
            _ => "original"
        };
        await ObserveAsync("preferences.snapshot", new JsonObject
        {
            ["live_mode"] = prefs.GooglePhotosLiveStrategy ?? "automatic",
            ["quality"] = quality,
            ["auth_state"] = string.IsNullOrWhiteSpace(email) ? "signed_out" : "selected"
        }, ct: ct).ConfigureAwait(false);

        string blockedReason = ResolveBackupBlockedReason(email);
        await ObserveAsync("backup.conditions", new JsonObject
        {
            ["blocked_reason"] = blockedReason
        }, ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Fire-and-forget telemetry reporting when a Server task reaches a terminal state.
    /// Reports <c>backup.batch</c> (backup/sync jobs), <c>transfer.batch</c> (restore jobs),
    /// and <c>error.operation</c> on failure. Never throws or blocks the caller.
    /// </summary>
    public void ObserveTaskTerminal(ServerTaskStatus task, string? exceptionType = null)
    {
        if (!started && !ServerLaunchManager.IsInitialized(options, settingsStore.Snapshot()))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                long durationMs = task.FinishedAt.HasValue
                    ? Math.Max(0L, (long)(task.FinishedAt.Value - task.StartedAt).TotalMilliseconds)
                    : 0L;
                int total = task.CopiedCount + task.SkippedCount + task.FailedCount;
                bool success = task.State == ServerTaskState.Completed && task.FailedCount == 0;
                string status = task.State == ServerTaskState.Cancelled
                    ? "cancelled"
                    : success ? "completed" : "failed";

                string eventName = task.Kind is ServerTaskKind.IPhoneSync or ServerTaskKind.AndroidSync
                    ? "transfer.batch"
                    : "backup.batch";

                var fields = new JsonObject
                {
                    ["status"] = status,
                    ["source"] = "server",
                    ["operation"] = task.Kind.ToString(),
                    ["media_total"] = total,
                    ["media_success"] = task.CopiedCount,
                    ["media_skipped"] = task.SkippedCount,
                    ["media_failed"] = task.FailedCount,
                    ["resource_total"] = total,
                    ["resource_success"] = task.CopiedCount + task.SkippedCount,
                    ["resource_failed"] = task.FailedCount,
                    ["duration_ms"] = durationMs,
                    ["success"] = success
                };

                await ObserveAsync(eventName, fields, id: task.TaskId).ConfigureAwait(false);

                if (eventName == "backup.batch" && (task.CopiedCount + task.FailedCount) > 0)
                {
                    await SafeCallAsync("event", new JsonObject
                    {
                        ["name"] = task.FailedCount > 0 || task.State == ServerTaskState.Failed
                            ? "backup_failure"
                            : "backup_success"
                    }).ConfigureAwait(false);
                }

                if (task.State == ServerTaskState.Failed)
                {
                    await ObserveAsync("error.operation", new JsonObject
                    {
                        ["error_code"] = task.ErrorCode ?? "TASK_FAILED",
                        ["exception_type"] = exceptionType ?? "TaskFailure",
                        ["stage"] = task.Kind.ToString()
                    }, id: task.TaskId).ConfigureAwait(false);
                }
            }
            catch
            {
                // Telemetry must never surface errors to task execution.
            }
        });
    }

    public async Task FlushOnShutdownAsync()
    {
        CancellationTokenSource? ctsToCancel;
        lock (sync)
        {
            ctsToCancel = loopCts;
            loopCts = null;
        }

        try { ctsToCancel?.Cancel(); } catch { }

        if (!started)
        {
            ctsToCancel?.Dispose();
            return;
        }

        try
        {
            using var flushCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await SafeCallAsync("flush", null, flushCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Never block graceful shutdown.
        }
        finally
        {
            ctsToCancel?.Dispose();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? ctsToCancel;
        lock (sync)
        {
            ctsToCancel = loopCts;
            loopCts = null;
        }
        try { ctsToCancel?.Cancel(); } catch { }
        ctsToCancel?.Dispose();
    }

    private async Task RunPeriodicLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await SafeCallAsync("lifecycle", new JsonObject { ["phase"] = "heartbeat" }, ct).ConfigureAwait(false);
                await SnapshotFactsAsync(ct).ConfigureAwait(false);
                await SafeCallAsync("flush", null, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Never crash background loop.
        }
    }

    private async Task<JsonObject> SafeCallAsync(string action, JsonObject? payload = null, CancellationToken ct = default)
    {
        try
        {
            return await runtime.CallAsync(action, payload, ct).ConfigureAwait(false);
        }
        catch
        {
            return new JsonObject { ["ok"] = false, ["error"] = "REMOTE_UNAVAILABLE" };
        }
    }

    private string ResolveBackupBlockedReason(string googleEmail)
    {
        try
        {
            libraryRegistry.Refresh();
            LibraryRoot? primary = libraryRegistry.GetPrimaryRoot();
            if (primary is null) return "no_archive";
            if (primary.IsInaccessible) return "archive_locked";
            if (string.IsNullOrWhiteSpace(googleEmail)) return "signed_out";
            return "ready";
        }
        catch
        {
            return "unknown";
        }
    }

    private bool IsLockedLocked(string key) =>
        policy["forced"] is JsonArray forced && forced.Any(x => string.Equals(x?.GetValue<string>(), key, StringComparison.Ordinal));

    private JsonObject ReadPolicyFromDisk()
    {
        try
        {
            if (File.Exists(policyPath))
            {
                return JsonNode.Parse(File.ReadAllText(policyPath))?.AsObject() ?? new JsonObject();
            }
        }
        catch
        {
        }
        return new JsonObject();
    }

    private void SavePolicyToDiskLocked()
    {
        try
        {
            Directory.CreateDirectory(servicesDir);
            string staging = policyPath + ".new";
            File.WriteAllText(staging, policy.ToJsonString());
            File.Move(staging, policyPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static JsonObject BuildCurrentPolicyValues(PersistedServerSettings snap)
    {
        ServerPreferences p = snap.Preferences ?? new ServerPreferences();
        bool unlimited = string.Equals(p.GooglePhotosQuality, "unlimited", StringComparison.OrdinalIgnoreCase);
        bool saver = string.Equals(p.GooglePhotosQuality, "storageSaver", StringComparison.OrdinalIgnoreCase);

        return new JsonObject
        {
            ["CurrentLanguage"] = CultureInfo.CurrentUICulture.Name,
            ["GroupMediaByDevice"] = p.GroupMediaByDevice,
            ["SyncExifToLastWriteTime"] = p.SyncExifToLastWriteTime,
            ["SyncExifToCreationTime"] = p.SyncExifToCreationTime,
            ["AutoCompleteLivePhotoPair"] = p.AutoCompleteLivePair,
            ["AutoCompleteAaeSidecar"] = p.AutoCompleteAaeSidecar,
            ["AutoCompleteRawJpg"] = p.AutoCompleteRawJpg,
            ["ReadTimeoutSeconds"] = p.ReadTimeoutSeconds,
            ["GooglePhotosThreads"] = p.GooglePhotosThreads,
            ["GooglePhotosUnlimitedQuality"] = unlimited,
            ["GooglePhotosStorageSaver"] = saver,
            ["GooglePhotosLiveStrategy"] = p.GooglePhotosLiveStrategy,
            ["GooglePhotosSkipExistingFilenames"] = p.GooglePhotosSkipExistingFilenames,
            ["GooglePhotosTimeoutSeconds"] = p.GooglePhotosTimeoutSeconds,
            ["GooglePhotosAutoRetryAttempts"] = p.GooglePhotosAutoRetryAttempts,
            ["GooglePhotosRetryDelaySeconds"] = 5,
            ["PreviewMuted"] = false,
            ["AndroidBackupMinFileSizeKb"] = 0,
            ["AndroidBackupIgnoreSmallImages"] = false,
            ["AndroidBackupIncludePhotos"] = true,
            ["AndroidBackupIncludeVideos"] = true
        };
    }

    private void ApplyResolvedValuesToSettings(JsonObject resolvedPolicy)
    {
        if (resolvedPolicy["values"] is not JsonObject resolved)
        {
            return;
        }

        settingsStore.Update(s =>
        {
            ServerPreferences p = s.Preferences ?? new ServerPreferences();
            ServerPreferences next = p;

            bool? GetBool(string k) => resolved[k] is JsonValue v && v.TryGetValue(out bool b) ? b : null;
            int? GetInt(string k) => resolved[k] is JsonValue v && v.TryGetValue(out int n) ? n : null;
            string? GetStr(string k) => resolved[k] is JsonValue v && v.TryGetValue(out string? str) ? str : null;

            if (GetBool("GroupMediaByDevice") is bool gmbd) next = next with { GroupMediaByDevice = gmbd };
            if (GetBool("SyncExifToLastWriteTime") is bool sem) next = next with { SyncExifToLastWriteTime = sem };
            if (GetBool("SyncExifToCreationTime") is bool sec) next = next with { SyncExifToCreationTime = sec };
            if (GetBool("AutoCompleteLivePhotoPair") is bool acl) next = next with { AutoCompleteLivePair = acl };
            if (GetBool("AutoCompleteAaeSidecar") is bool aca) next = next with { AutoCompleteAaeSidecar = aca };
            if (GetBool("AutoCompleteRawJpg") is bool acr) next = next with { AutoCompleteRawJpg = acr };
            if (GetInt("ReadTimeoutSeconds") is int rts) next = next with { ReadTimeoutSeconds = Math.Clamp(rts, 10, 120) };
            if (GetInt("GooglePhotosThreads") is int gpt) next = next with { GooglePhotosThreads = Math.Clamp(gpt, 1, 6) };
            if (GetInt("GooglePhotosTimeoutSeconds") is int gpto) next = next with { GooglePhotosTimeoutSeconds = Math.Clamp(gpto, 30, 120) };
            if (GetInt("GooglePhotosAutoRetryAttempts") is int gpr) next = next with { GooglePhotosAutoRetryAttempts = Math.Clamp(gpr, 1, 5) };
            if (GetBool("GooglePhotosSkipExistingFilenames") is bool gpse) next = next with { GooglePhotosSkipExistingFilenames = gpse };
            if (GetStr("GooglePhotosLiveStrategy") is string gpls && !string.IsNullOrWhiteSpace(gpls))
            {
                string norm = gpls.Trim().ToLowerInvariant() switch
                {
                    "motion" or "motionphoto" => "motion",
                    "applepair" or "apple_pair" or "pair" => "applePair",
                    "applereconcile" or "apple_reconcile" or "reconcile" => "appleReconcile",
                    _ => "automatic"
                };
                next = next with { GooglePhotosLiveStrategy = norm };
            }

            bool? saver = GetBool("GooglePhotosStorageSaver");
            bool? unlimited = GetBool("GooglePhotosUnlimitedQuality");
            if (saver == true) next = next with { GooglePhotosQuality = "storageSaver" };
            else if (unlimited == true) next = next with { GooglePhotosQuality = "unlimited" };
            else if (saver == false && unlimited == false) next = next with { GooglePhotosQuality = "original" };

            return next == p ? s : s with { Preferences = next };
        });
    }
}

public sealed class ServerRemoteHostedService(
    ServerRemoteService remoteService,
    IHostApplicationLifetime lifetime) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifetime.ApplicationStarted.Register(() =>
        {
            _ = Task.Run(() => remoteService.StartIfInitializedAsync(CancellationToken.None));
        });
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await remoteService.FlushOnShutdownAsync().ConfigureAwait(false);
    }
}
