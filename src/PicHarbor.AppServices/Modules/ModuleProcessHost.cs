using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Platform;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Callback surface provided by <see cref="ModuleManager"/> to a live <see cref="ModuleProcessHost"/>.
/// </summary>
internal interface IModuleHostCallbacks
{
    void AppendLog(string moduleId, ModuleLogEntry entry);
    JsonObject ReadSettings(ModuleManifest manifest);
    Task<JsonObject> WriteSettingsFromModuleAsync(ModuleManifest manifest, JsonObject patch, CancellationToken ct);
    void RecordReportedStatus(string moduleId, ModuleReportedStatus status);
    void UpdateSubscribedEvents(string moduleId, IReadOnlyList<string> topics);
    void UpdateRegisteredCommands(string moduleId, IReadOnlyList<string> commandIds);
    Task<ModuleEgressGrant> RequestNetworkEgressAsync(ModuleManifest manifest, ModuleEgressRequest request, CancellationToken ct);
}

/// <summary>
/// Owns a single isolated native module OS process, its stdio JSON-RPC 2.0 transport,
/// handshake/capability negotiation, capability enforcement gate, stderr collection, and graceful stop.
/// </summary>
internal sealed class ModuleProcessHost : IAsyncDisposable
{
    private readonly ModuleManifest manifest;
    private readonly string packageDirectory;
    private readonly string moduleDataDirectory;
    private readonly string hostVersion;
    private readonly IModuleHostCallbacks callbacks;
    private readonly TimeSpan handshakeTimeout;
    private readonly TimeSpan gracefulStopTimeout;
    private readonly TimeSpan commandTimeout;
    private readonly HashSet<string> declaredCapabilities;
    private readonly HashSet<string> negotiatedCapabilities = new(StringComparer.Ordinal);
    private readonly HashSet<string> subscribedEvents = new(StringComparer.Ordinal);
    private readonly HashSet<string> registeredCommands = new(StringComparer.Ordinal);
    private readonly object stateGate = new();

    private Process? process;
    private ModuleJsonRpcTransport? transport;
    private Task? stderrPumpTask;
    private int intentionalStop;
    private int exitNotified;
    private int disposed;

    public event Action<int?, string>? UnexpectedExit;

    public ModuleProcessHost(
        ModuleManifest manifest,
        string packageDirectory,
        string moduleDataDirectory,
        string hostVersion,
        IModuleHostCallbacks callbacks,
        TimeSpan handshakeTimeout,
        TimeSpan gracefulStopTimeout,
        TimeSpan commandTimeout)
    {
        this.manifest = manifest;
        this.packageDirectory = Path.GetFullPath(packageDirectory);
        this.moduleDataDirectory = Path.GetFullPath(moduleDataDirectory);
        this.hostVersion = hostVersion;
        this.callbacks = callbacks;
        this.handshakeTimeout = handshakeTimeout;
        this.gracefulStopTimeout = gracefulStopTimeout;
        this.commandTimeout = commandTimeout;
        declaredCapabilities = new HashSet<string>(manifest.Capabilities, StringComparer.Ordinal);
    }

    public int? ProcessId
    {
        get
        {
            try
            {
                return process is { HasExited: false } ? process.Id : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public IReadOnlyList<string> NegotiatedCapabilities
    {
        get
        {
            lock (stateGate)
            {
                return negotiatedCapabilities.OrderBy(x => x, StringComparer.Ordinal).ToList();
            }
        }
    }

    public IReadOnlyList<string> SubscribedEvents
    {
        get
        {
            lock (stateGate)
            {
                return subscribedEvents.OrderBy(x => x, StringComparer.Ordinal).ToList();
            }
        }
    }

    public IReadOnlyList<string> RegisteredCommands
    {
        get
        {
            lock (stateGate)
            {
                return registeredCommands.OrderBy(x => x, StringComparer.Ordinal).ToList();
            }
        }
    }

    /// <summary>
    /// Spawns the isolated process, performs <c>module.initialize</c> handshake and capability negotiation,
    /// then invokes <c>module.start</c>.
    /// </summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (manifest.Execution is null
            || !string.Equals(manifest.Execution.Kind, ModuleExecutionLayers.NativeProcess, StringComparison.Ordinal)
            || manifest.Execution.Entry is null)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.UnsupportedExecutionLayer,
                $"Execution layer '{manifest.Execution?.Kind ?? "unknown"}' is not supported by this host version.");
        }

        Directory.CreateDirectory(moduleDataDirectory);
        ModuleProcessEntry entry = ResolvePlatformEntry(manifest.Execution.Entry);
        ProcessStartInfo startInfo = BuildProcessStartInfo(entry);

        try
        {
            process = Process.Start(startInfo)
                ?? throw new ModuleFrameworkException(
                    ModuleErrorCodes.ProcessStartFailed,
                    $"Failed to spawn process for module '{manifest.Id}'.");
        }
        catch (ModuleFrameworkException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ProcessStartFailed,
                $"Failed to launch module '{manifest.Id}' ({entry.Command}): {ex.Message}",
                ex);
        }

        process.EnableRaisingEvents = true;
        process.Exited += OnProcessExited;

        stderrPumpTask = Task.Run(() => PumpStderrAsync(process.StandardError));
        transport = new ModuleJsonRpcTransport(
            process.StandardInput,
            process.StandardOutput,
            HandleIncomingRpcAsync,
            (level, msg) => callbacks.AppendLog(
                manifest.Id,
                new ModuleLogEntry(DateTimeOffset.UtcNow, level, "rpc", msg)));

        // Grant only declared v1-active capabilities (least privilege).
        List<string> granted = manifest.Capabilities
            .Where(ModuleCapabilities.ActiveV1.Contains)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        // Populate negotiated capabilities before initialize so the module can call permitted host APIs during init if needed.
        lock (stateGate)
        {
            negotiatedCapabilities.Clear();
            foreach (string cap in granted)
            {
                negotiatedCapabilities.Add(cap);
            }
        }

        try
        {
            var initParams = new JsonObject
            {
                ["protocolVersion"] = ModuleConstants.ProtocolVersion,
                ["hostApiVersion"] = ModuleConstants.HostApiVersion,
                ["host"] = new JsonObject
                {
                    ["name"] = "PicHarbor",
                    ["version"] = hostVersion,
                    ["executionLayer"] = ModuleExecutionLayers.NativeProcess,
                    ["platform"] = GetCurrentPlatformName()
                },
                ["module"] = new JsonObject
                {
                    ["id"] = manifest.Id,
                    ["version"] = manifest.Version,
                    ["dataDir"] = moduleDataDirectory
                },
                ["grantedCapabilities"] = new JsonArray(granted.Select(c => JsonValue.Create(c)).ToArray()),
                ["declaredCapabilities"] = new JsonArray(manifest.Capabilities.Select(c => JsonValue.Create(c)).ToArray()),
                ["settings"] = callbacks.ReadSettings(manifest)
            };

            JsonNode? initResultNode = await transport.SendRequestAsync("module.initialize", initParams, handshakeTimeout, ct).ConfigureAwait(false);
            ValidateHandshakeResult(initResultNode, granted);

            await transport.SendRequestAsync("module.start", new JsonObject(), handshakeTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not ModuleFrameworkException)
        {
            await TerminateImmediatelyAsync().ConfigureAwait(false);
            throw new ModuleFrameworkException(
                ModuleErrorCodes.HandshakeFailed,
                $"Module '{manifest.Id}' failed initialize/start handshake: {ex.Message}",
                ex);
        }
        catch (ModuleFrameworkException)
        {
            await TerminateImmediatelyAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Sends <c>module.settings.changed</c> notification to the running module.</summary>
    public Task NotifySettingsChangedAsync(JsonObject effectiveSettings, IReadOnlyList<string> changedKeys, CancellationToken ct = default)
    {
        if (transport is null)
        {
            return Task.CompletedTask;
        }

        var payload = new JsonObject
        {
            ["settings"] = effectiveSettings.DeepClone(),
            ["changedKeys"] = new JsonArray(changedKeys.Select(k => JsonValue.Create(k)).ToArray())
        };
        return transport.SendNotificationAsync("module.settings.changed", payload, ct);
    }

    /// <summary>Delivers a subscribed host event notification to the running module.</summary>
    public Task PublishEventAsync(string topic, JsonObject? payload, CancellationToken ct = default)
    {
        if (transport is null)
        {
            return Task.CompletedTask;
        }

        bool isSubscribed;
        lock (stateGate)
        {
            isSubscribed = subscribedEvents.Contains(topic) || subscribedEvents.Contains("*");
        }

        if (!isSubscribed)
        {
            return Task.CompletedTask;
        }

        var msg = new JsonObject
        {
            ["topic"] = topic,
            ["timestampUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["payload"] = payload?.DeepClone() ?? new JsonObject()
        };
        return transport.SendNotificationAsync("module.event", msg, ct);
    }

    /// <summary>Invokes a declared command on the running module via <c>module.command.invoke</c>.</summary>
    public async Task<JsonNode?> InvokeCommandAsync(string commandId, JsonObject? arguments, CancellationToken ct = default)
    {
        if (transport is null)
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ModuleNotRunning, $"Module '{manifest.Id}' is not running.");
        }

        bool declared = manifest.Contributions.Commands.Any(c => string.Equals(c.Id, commandId, StringComparison.Ordinal));
        if (!declared)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.CommandFailed,
                $"Command '{commandId}' is not declared in manifest for module '{manifest.Id}'.");
        }

        if (!HasCapability(ModuleCapabilities.CommandsRegister))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.CapabilityDenied,
                $"Module '{manifest.Id}' does not have the '{ModuleCapabilities.CommandsRegister}' capability.");
        }

        var payload = new JsonObject
        {
            ["commandId"] = commandId,
            ["arguments"] = arguments?.DeepClone() ?? new JsonObject()
        };

        try
        {
            return await transport.SendRequestAsync("module.command.invoke", payload, commandTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not ModuleFrameworkException)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.CommandFailed,
                $"Command '{commandId}' on module '{manifest.Id}' failed: {ex.Message}",
                ex);
        }
    }

    /// <summary>Sends a health check request (<c>module.health</c>) and records reported status if returned.</summary>
    public async Task<ModuleReportedStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (transport is null)
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ModuleNotRunning, $"Module '{manifest.Id}' is not running.");
        }

        JsonNode? resNode = await transport.SendRequestAsync("module.health", new JsonObject(), handshakeTimeout, ct).ConfigureAwait(false);
        JsonObject? obj = resNode as JsonObject;
        bool healthy = obj?["healthy"]?.GetValue<bool>() ?? true;
        string health = obj?["status"]?.GetValue<string>() ?? (healthy ? "healthy" : "unhealthy");
        string summary = obj?["message"]?.GetValue<string>() ?? (healthy ? "OK" : "Unhealthy");
        JsonObject? details = obj?["details"] as JsonObject;
        var status = new ModuleReportedStatus(health, summary, DateTimeOffset.UtcNow, details?.DeepClone() as JsonObject);
        callbacks.RecordReportedStatus(manifest.Id, status);
        return status;
    }

    /// <summary>Gracefully stops the module via <c>module.stop</c> and kills the process tree if timeout expires.</summary>
    public async Task StopGracefullyAsync(CancellationToken ct = default)
    {
        Interlocked.Exchange(ref intentionalStop, 1);

        if (transport is not null && process is { HasExited: false })
        {
            try
            {
                await transport.SendRequestAsync("module.stop", new JsonObject(), gracefulStopTimeout, ct).ConfigureAwait(false);
            }
            catch
            {
                // Continue to stream close / process termination.
            }
        }

        if (process is not null)
        {
            try
            {
                process.StandardInput.Close();
            }
            catch
            {
                // Ignore if already closed.
            }

            if (!process.HasExited)
            {
                try
                {
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    waitCts.CancelAfter(gracefulStopTimeout);
                    await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    TryKillProcessTree(process);
                }
            }
        }

        await DisposeAsync().ConfigureAwait(false);
    }

    private void ValidateHandshakeResult(JsonNode? initResultNode, List<string> granted)
    {
        if (initResultNode is not JsonObject obj)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.HandshakeFailed,
                $"Module '{manifest.Id}' returned an invalid initialize result.");
        }

        string? proto = obj["protocolVersion"]?.GetValue<string>();
        if (!ModuleApiVersion.TryParse(proto, out ModuleApiVersion moduleProto)
            || !ModuleApiVersion.TryParse(ModuleConstants.ProtocolVersion, out ModuleApiVersion hostProto)
            || moduleProto.Major != hostProto.Major)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.HandshakeFailed,
                $"Module '{manifest.Id}' negotiated incompatible protocolVersion '{proto ?? "null"}' (host supports {ModuleConstants.ProtocolVersion}).");
        }

        if (obj["acceptedCapabilities"] is JsonArray acceptedArr)
        {
            var accepted = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonNode? item in acceptedArr)
            {
                string? cap = item?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(cap))
                {
                    continue;
                }

                if (!granted.Contains(cap, StringComparer.Ordinal))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.HandshakeFailed,
                        $"Module '{manifest.Id}' attempted to claim ungranted capability '{cap}' during handshake.");
                }

                accepted.Add(cap);
            }

            lock (stateGate)
            {
                negotiatedCapabilities.Clear();
                foreach (string cap in accepted)
                {
                    negotiatedCapabilities.Add(cap);
                }
            }
        }
    }

    private async Task<JsonNode?> HandleIncomingRpcAsync(string method, JsonObject? parameters, bool isRequest, CancellationToken ct)
    {
        switch (method)
        {
            case "host.log":
            {
                RequireCapability(ModuleCapabilities.Logging, method);
                string level = parameters?["level"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "info";
                if (level is not ("debug" or "info" or "warn" or "error"))
                {
                    level = "info";
                }

                string message = parameters?["message"]?.GetValue<string>() ?? "";
                JsonObject? fields = parameters?["fields"] as JsonObject;
                callbacks.AppendLog(
                    manifest.Id,
                    new ModuleLogEntry(DateTimeOffset.UtcNow, level, "module", message, fields?.DeepClone() as JsonObject));
                return new JsonObject { ["ok"] = true };
            }

            case "host.settings.get":
            {
                RequireCapability(ModuleCapabilities.SettingsRead, method);
                JsonObject settings = callbacks.ReadSettings(manifest);
                string? key = parameters?["key"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(key))
                {
                    if (!settings.TryGetPropertyValue(key, out JsonNode? val))
                    {
                        throw new ModuleFrameworkException(
                            ModuleErrorCodes.SettingsInvalid,
                            $"Setting key '{key}' does not exist in schema for module '{manifest.Id}'.");
                    }

                    return new JsonObject
                    {
                        ["key"] = key,
                        ["value"] = val?.DeepClone()
                    };
                }

                return new JsonObject { ["settings"] = settings };
            }

            case "host.settings.set":
            {
                RequireCapability(ModuleCapabilities.SettingsWrite, method);
                if (parameters?["values"] is not JsonObject valuesPatch)
                {
                    throw new JsonRpcCallException(
                        ModuleJsonRpcTransport.ErrorInvalidParams,
                        "host.settings.set requires a 'values' object.");
                }

                JsonObject updated = await callbacks.WriteSettingsFromModuleAsync(manifest, valuesPatch, ct).ConfigureAwait(false);
                return new JsonObject { ["settings"] = updated };
            }

            case "host.status.report":
            {
                RequireCapability(ModuleCapabilities.StatusReport, method);
                string health = parameters?["health"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "healthy";
                string summary = parameters?["summary"]?.GetValue<string>() ?? "";
                JsonObject? details = parameters?["details"] as JsonObject;
                var reported = new ModuleReportedStatus(health, summary, DateTimeOffset.UtcNow, details?.DeepClone() as JsonObject);
                callbacks.RecordReportedStatus(manifest.Id, reported);
                return new JsonObject { ["ok"] = true };
            }

            case "host.events.subscribe":
            {
                RequireCapability(ModuleCapabilities.EventsSubscribe, method);
                if (parameters?["topics"] is not JsonArray topicsArr)
                {
                    throw new JsonRpcCallException(
                        ModuleJsonRpcTransport.ErrorInvalidParams,
                        "host.events.subscribe requires a 'topics' string array.");
                }

                List<string> snapshot;
                lock (stateGate)
                {
                    foreach (JsonNode? n in topicsArr)
                    {
                        string? topic = n?.GetValue<string>()?.Trim();
                        if (!string.IsNullOrEmpty(topic))
                        {
                            subscribedEvents.Add(topic);
                        }
                    }

                    snapshot = subscribedEvents.OrderBy(x => x, StringComparer.Ordinal).ToList();
                }

                callbacks.UpdateSubscribedEvents(manifest.Id, snapshot);
                return new JsonObject
                {
                    ["subscribed"] = new JsonArray(snapshot.Select(s => JsonValue.Create(s)).ToArray())
                };
            }

            case "host.events.unsubscribe":
            {
                RequireCapability(ModuleCapabilities.EventsSubscribe, method);
                if (parameters?["topics"] is not JsonArray topicsArr)
                {
                    throw new JsonRpcCallException(
                        ModuleJsonRpcTransport.ErrorInvalidParams,
                        "host.events.unsubscribe requires a 'topics' string array.");
                }

                List<string> snapshot;
                lock (stateGate)
                {
                    foreach (JsonNode? n in topicsArr)
                    {
                        string? topic = n?.GetValue<string>()?.Trim();
                        if (!string.IsNullOrEmpty(topic))
                        {
                            subscribedEvents.Remove(topic);
                        }
                    }

                    snapshot = subscribedEvents.OrderBy(x => x, StringComparer.Ordinal).ToList();
                }

                callbacks.UpdateSubscribedEvents(manifest.Id, snapshot);
                return new JsonObject
                {
                    ["subscribed"] = new JsonArray(snapshot.Select(s => JsonValue.Create(s)).ToArray())
                };
            }

            case "host.commands.register":
            {
                RequireCapability(ModuleCapabilities.CommandsRegister, method);
                if (parameters?["commands"] is not JsonArray cmdsArr)
                {
                    throw new JsonRpcCallException(
                        ModuleJsonRpcTransport.ErrorInvalidParams,
                        "host.commands.register requires a 'commands' string array.");
                }

                HashSet<string> declaredCmdIds = manifest.Contributions.Commands
                    .Select(c => c.Id)
                    .ToHashSet(StringComparer.Ordinal);

                var requested = new List<string>();
                foreach (JsonNode? n in cmdsArr)
                {
                    string? cmdId = n?.GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(cmdId))
                    {
                        continue;
                    }

                    if (!declaredCmdIds.Contains(cmdId))
                    {
                        throw new ModuleFrameworkException(
                            ModuleErrorCodes.CommandFailed,
                            $"Module '{manifest.Id}' cannot register undeclared command '{cmdId}'. Declare it under contributions.commands.");
                    }

                    requested.Add(cmdId);
                }

                List<string> snapshot;
                lock (stateGate)
                {
                    foreach (string cmdId in requested)
                    {
                        registeredCommands.Add(cmdId);
                    }

                    snapshot = registeredCommands.OrderBy(x => x, StringComparer.Ordinal).ToList();
                }

                callbacks.UpdateRegisteredCommands(manifest.Id, snapshot);
                return new JsonObject
                {
                    ["registered"] = new JsonArray(snapshot.Select(s => JsonValue.Create(s)).ToArray())
                };
            }

            case "host.network.egress":
            {
                if (!declaredCapabilities.Contains(ModuleCapabilities.NetworkEgress))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.CapabilityDenied,
                        $"Capability '{ModuleCapabilities.NetworkEgress}' was not declared for module '{manifest.Id}'.");
                }

                string protocol = parameters?["protocol"]?.GetValue<string>() ?? "https";
                string host = parameters?["host"]?.GetValue<string>() ?? "";
                int port = parameters?["port"]?.GetValue<int>() ?? 443;
                ModuleEgressGrant grant = await callbacks.RequestNetworkEgressAsync(
                    manifest,
                    new ModuleEgressRequest(manifest.Id, protocol, host, port),
                    ct).ConfigureAwait(false);
                if (!grant.Granted)
                {
                    throw new ModuleFrameworkException(
                        grant.ErrorCode ?? ModuleErrorCodes.CapabilityNotImplemented,
                        grant.Message ?? "Network egress request denied.");
                }

                return new JsonObject
                {
                    ["granted"] = true,
                    ["proxyEndpoint"] = grant.ProxyEndpoint?.ToString()
                };
            }

            default:
                throw new JsonRpcCallException(
                    ModuleJsonRpcTransport.ErrorMethodNotFound,
                    $"Unknown host RPC method '{method}'.");
        }
    }

    private bool HasCapability(string capability)
    {
        lock (stateGate)
        {
            return negotiatedCapabilities.Contains(capability);
        }
    }

    private void RequireCapability(string capability, string method)
    {
        if (!HasCapability(capability))
        {
            callbacks.AppendLog(
                manifest.Id,
                new ModuleLogEntry(
                    DateTimeOffset.UtcNow,
                    "warn",
                    "host",
                    $"Denied RPC '{method}': missing required capability '{capability}'."));
            throw new ModuleFrameworkException(
                ModuleErrorCodes.CapabilityDenied,
                $"Capability '{capability}' was not declared/granted for module '{manifest.Id}' (attempted '{method}').");
        }
    }

    private async Task PumpStderrAsync(StreamReader stderr)
    {
        try
        {
            while (true)
            {
                string? line = await stderr.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    callbacks.AppendLog(
                        manifest.Id,
                        new ModuleLogEntry(DateTimeOffset.UtcNow, "warn", "stderr", line));
                }
            }
        }
        catch
        {
            // Process exited or stream closed.
        }
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref intentionalStop) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref exitNotified, 1) != 0)
        {
            return;
        }

        int? exitCode = null;
        try
        {
            exitCode = process?.ExitCode;
        }
        catch
        {
            // Ignore if process handle already disposed.
        }

        UnexpectedExit?.Invoke(exitCode, $"Process exited unexpectedly with code {exitCode?.ToString() ?? "unknown"}.");
    }

    private ProcessStartInfo BuildProcessStartInfo(ModuleProcessEntry entry)
    {
        string workingDir = string.IsNullOrWhiteSpace(entry.WorkingDirectory)
            ? packageDirectory
            : Path.GetFullPath(Path.Combine(packageDirectory, entry.WorkingDirectory));

        if (!IsPathInside(packageDirectory, workingDir))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Working directory '{entry.WorkingDirectory}' escapes package root.");
        }

        string executable = ResolveCommandExecutable(entry.Command);
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDir
        };

        if (string.Equals(entry.Command, ModuleConstants.PythonCommandToken, StringComparison.Ordinal))
        {
            startInfo.ArgumentList.Add("-u");
        }

        foreach (string arg in entry.Args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        startInfo.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        startInfo.Environment["PYTHONUNBUFFERED"] = "1";
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PICHARBOR_MODULE_ID"] = manifest.Id;
        startInfo.Environment["PICHARBOR_MODULE_VERSION"] = manifest.Version;
        startInfo.Environment["PICHARBOR_MODULE_DATA_DIR"] = moduleDataDirectory;
        startInfo.Environment["PICHARBOR_HOST_API_VERSION"] = ModuleConstants.HostApiVersion;

        if (entry.Env is not null)
        {
            foreach ((string key, string value) in entry.Env)
            {
                if (!string.IsNullOrWhiteSpace(key)
                    && !key.StartsWith("PICHARBOR_", StringComparison.OrdinalIgnoreCase))
                {
                    startInfo.Environment[key] = value;
                }
            }
        }

        return startInfo;
    }

    private string ResolveCommandExecutable(string command)
    {
        if (string.Equals(command, ModuleConstants.PythonCommandToken, StringComparison.Ordinal))
        {
            try
            {
                string located = PlatformServices.PythonRuntime.LocatePythonExecutable(GooglePhotosSyncEngine.PythonDirectory);
                if (!string.IsNullOrWhiteSpace(located) && File.Exists(located))
                {
                    return located;
                }
            }
            catch
            {
                // Fall back to system python3 / python below.
            }

            return OperatingSystem.IsWindows() ? "python" : "python3";
        }

        if (command.Contains('/') || command.Contains('\\'))
        {
            string resolved = Path.GetFullPath(Path.Combine(packageDirectory, command));
            if (!IsPathInside(packageDirectory, resolved))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Entry command '{command}' escapes module package root.");
            }

            return resolved;
        }

        return command;
    }

    private static ModuleProcessEntry ResolvePlatformEntry(ModuleProcessEntry baseEntry)
    {
        if (baseEntry.PlatformOverrides is null || baseEntry.PlatformOverrides.Count == 0)
        {
            return baseEntry;
        }

        string platform = GetCurrentPlatformName();
        return baseEntry.PlatformOverrides.TryGetValue(platform, out ModuleProcessEntry? overridden)
            ? overridden
            : baseEntry;
    }

    private static string GetCurrentPlatformName()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "windows";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "macos";
        return "linux";
    }

    private static bool IsPathInside(string rootDir, string candidatePath)
    {
        string normalizedRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(normalizedRoot, normalizedCandidate, cmp)
            || normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, cmp);
    }

    private async Task TerminateImmediatelyAsync()
    {
        Interlocked.Exchange(ref intentionalStop, 1);
        if (process is not null)
        {
            TryKillProcessTree(process);
        }

        await DisposeAsync().ConfigureAwait(false);
    }

    private static void TryKillProcessTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process already exited.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref intentionalStop, 1);

        if (transport is not null)
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            transport = null;
        }

        if (process is not null)
        {
            process.Exited -= OnProcessExited;
            TryKillProcessTree(process);
            process.Dispose();
            process = null;
        }

        if (stderrPumpTask is not null)
        {
            try
            {
                await stderrPumpTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort stderr drain.
            }
        }
    }
}
