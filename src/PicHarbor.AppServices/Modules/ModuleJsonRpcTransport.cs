using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// JSON-RPC 2.0 error object returned on protocol or capability failures.
/// </summary>
public sealed record JsonRpcErrorObject(int Code, string Message, JsonNode? Data = null);

/// <summary>
/// Exception thrown when a JSON-RPC request returns an error response or fails transport delivery.
/// </summary>
public sealed class JsonRpcCallException : Exception
{
    /// <summary>JSON-RPC error code.</summary>
    public int Code { get; }

    /// <summary>Optional structured error data.</summary>
    public JsonNode? ErrorData { get; }

    /// <summary>Creates a new <see cref="JsonRpcCallException"/>.</summary>
    public JsonRpcCallException(int code, string message, JsonNode? errorData = null)
        : base(message)
    {
        Code = code;
        ErrorData = errorData;
    }
}

/// <summary>
/// Bidirectional NDJSON (newline-delimited UTF-8 JSON) JSON-RPC 2.0 transport over stdio streams.
/// Mirrors the MCP stdio framing model: one JSON-RPC message per newline-terminated line on stdin/stdout.
/// </summary>
public sealed class ModuleJsonRpcTransport : IAsyncDisposable
{
    /// <summary>Standard JSON-RPC error code: Invalid Request.</summary>
    public const int ErrorInvalidRequest = -32600;

    /// <summary>Standard JSON-RPC error code: Method Not Found.</summary>
    public const int ErrorMethodNotFound = -32601;

    /// <summary>Standard JSON-RPC error code: Invalid Params.</summary>
    public const int ErrorInvalidParams = -32602;

    /// <summary>Standard JSON-RPC error code: Internal Error.</summary>
    public const int ErrorInternal = -32603;

    /// <summary>PicHarbor JSON-RPC error code: Capability Denied.</summary>
    public const int ErrorCapabilityDenied = -32003;

    /// <summary>PicHarbor JSON-RPC error code: Capability Not Implemented.</summary>
    public const int ErrorCapabilityNotImplemented = -32004;

    /// <summary>PicHarbor JSON-RPC error code: Domain / Validation Failure.</summary>
    public const int ErrorDomainFailure = -32010;

    private readonly StreamWriter writer;
    private readonly StreamReader reader;
    private readonly Func<string, JsonObject?, bool, CancellationToken, Task<JsonNode?>> incomingHandler;
    private readonly Action<string, string>? diagnosticLogger;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> pending = new();
    private readonly CancellationTokenSource loopCts = new();
    private readonly Task readLoopTask;
    private long nextRequestId;
    private int disposed;

    /// <summary>Creates and starts the stdio JSON-RPC reader loop.</summary>
    public ModuleJsonRpcTransport(
        StreamWriter stdinWriter,
        StreamReader stdoutReader,
        Func<string, JsonObject?, bool, CancellationToken, Task<JsonNode?>> incomingHandler,
        Action<string, string>? diagnosticLogger = null)
    {
        writer = stdinWriter;
        reader = stdoutReader;
        this.incomingHandler = incomingHandler;
        this.diagnosticLogger = diagnosticLogger;
        readLoopTask = Task.Run(ReadLoopAsync);
    }

    /// <summary>Sends a JSON-RPC request to the module and awaits its result or error response.</summary>
    public async Task<JsonNode?> SendRequestAsync(string method, JsonObject? parameters, TimeSpan timeout, CancellationToken ct = default)
    {
        long id = Interlocked.Increment(ref nextRequestId);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;

        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method
        };
        if (parameters is not null)
        {
            message["params"] = parameters.DeepClone();
        }

        try
        {
            await WriteLineAsync(message, ct).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, loopCts.Token);
            timeoutCts.CancelAfter(timeout);

            using CancellationTokenRegistration reg = timeoutCts.Token.Register(() =>
            {
                if (pending.TryRemove(id, out TaskCompletionSource<JsonNode?>? removed))
                {
                    removed.TrySetException(new TimeoutException($"JSON-RPC request '{method}' timed out after {timeout.TotalMilliseconds:F0}ms."));
                }
            });

            return await tcs.Task.ConfigureAwait(false);
        }
        catch
        {
            pending.TryRemove(id, out _);
            throw;
        }
    }

    /// <summary>Sends a one-way JSON-RPC notification (no <c>id</c>, no response expected).</summary>
    public Task SendNotificationAsync(string method, JsonObject? parameters, CancellationToken ct = default)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method
        };
        if (parameters is not null)
        {
            message["params"] = parameters.DeepClone();
        }

        return WriteLineAsync(message, ct);
    }

    private async Task WriteLineAsync(JsonObject message, CancellationToken ct)
    {
        string line = message.ToJsonString();
        await writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await writer.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!loopCts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(loopCts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                JsonObject? msg;
                try
                {
                    msg = JsonNode.Parse(line) as JsonObject;
                }
                catch (JsonException ex)
                {
                    diagnosticLogger?.Invoke("warn", $"Ignored non-JSON stdout line from module: {ex.Message}");
                    continue;
                }

                if (msg is null)
                {
                    continue;
                }

                bool hasMethod = msg.TryGetPropertyValue("method", out JsonNode? methodNode) && methodNode is JsonValue;
                bool hasId = msg.TryGetPropertyValue("id", out JsonNode? idNode) && idNode is not null;

                if (hasMethod)
                {
                    string method = methodNode!.GetValue<string>();
                    JsonObject? parameters = msg["params"] as JsonObject;
                    JsonNode? clonedId = hasId ? idNode!.DeepClone() : null;
                    _ = Task.Run(() => HandleIncomingAsync(method, parameters, clonedId));
                }
                else if (hasId)
                {
                    HandleResponse(idNode!, msg);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (Exception ex)
        {
            diagnosticLogger?.Invoke("warn", $"JSON-RPC read loop ended with error: {ex.Message}");
        }
        finally
        {
            FailAllPending(new IOException("Module JSON-RPC stdio stream closed."));
        }
    }

    private void HandleResponse(JsonNode idNode, JsonObject msg)
    {
        if (!TryExtractNumericId(idNode, out long id))
        {
            return;
        }

        if (!pending.TryRemove(id, out TaskCompletionSource<JsonNode?>? tcs))
        {
            return;
        }

        if (msg.TryGetPropertyValue("error", out JsonNode? errNode) && errNode is JsonObject errObj)
        {
            int code = errObj["code"]?.GetValue<int>() ?? ErrorInternal;
            string message = errObj["message"]?.GetValue<string>() ?? "Unknown JSON-RPC error.";
            JsonNode? data = errObj["data"]?.DeepClone();
            tcs.TrySetException(new JsonRpcCallException(code, message, data));
            return;
        }

        JsonNode? result = msg.TryGetPropertyValue("result", out JsonNode? resNode) ? resNode?.DeepClone() : null;
        tcs.TrySetResult(result);
    }

    private async Task HandleIncomingAsync(string method, JsonObject? parameters, JsonNode? requestId)
    {
        bool isRequest = requestId is not null;
        try
        {
            JsonNode? result = await incomingHandler(method, parameters, isRequest, loopCts.Token).ConfigureAwait(false);
            if (isRequest)
            {
                var reply = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = requestId!.DeepClone(),
                    ["result"] = result ?? new JsonObject { ["ok"] = true }
                };
                await WriteLineAsync(reply, loopCts.Token).ConfigureAwait(false);
            }
        }
        catch (JsonRpcCallException rpcEx)
        {
            if (isRequest)
            {
                await SendErrorReplyAsync(requestId!, rpcEx.Code, rpcEx.Message, rpcEx.ErrorData).ConfigureAwait(false);
            }
            else
            {
                diagnosticLogger?.Invoke("warn", $"Rejected notification '{method}': {rpcEx.Message}");
            }
        }
        catch (ModuleFrameworkException modEx)
        {
            int code = modEx.ErrorCode switch
            {
                ModuleErrorCodes.CapabilityDenied => ErrorCapabilityDenied,
                ModuleErrorCodes.CapabilityNotImplemented => ErrorCapabilityNotImplemented,
                _ => ErrorDomainFailure
            };
            var data = new JsonObject { ["errorCode"] = modEx.ErrorCode };
            if (isRequest)
            {
                await SendErrorReplyAsync(requestId!, code, modEx.Message, data).ConfigureAwait(false);
            }
            else
            {
                diagnosticLogger?.Invoke("warn", $"Rejected notification '{method}' ({modEx.ErrorCode}): {modEx.Message}");
            }
        }
        catch (Exception ex)
        {
            if (isRequest)
            {
                await SendErrorReplyAsync(requestId!, ErrorInternal, ex.Message, null).ConfigureAwait(false);
            }
            else
            {
                diagnosticLogger?.Invoke("error", $"Error handling notification '{method}': {ex.Message}");
            }
        }
    }

    private async Task SendErrorReplyAsync(JsonNode requestId, int code, string message, JsonNode? data)
    {
        var errorObj = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        };
        if (data is not null)
        {
            errorObj["data"] = data.DeepClone();
        }

        var reply = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = requestId.DeepClone(),
            ["error"] = errorObj
        };

        try
        {
            await WriteLineAsync(reply, loopCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Ignore write errors if stream is closing.
        }
    }

    private void FailAllPending(Exception ex)
    {
        foreach (KeyValuePair<long, TaskCompletionSource<JsonNode?>> kv in pending)
        {
            if (pending.TryRemove(kv.Key, out TaskCompletionSource<JsonNode?>? tcs))
            {
                tcs.TrySetException(ex);
            }
        }
    }

    private static bool TryExtractNumericId(JsonNode node, out long id)
    {
        id = 0;
        if (node is JsonValue val)
        {
            if (val.TryGetValue(out long l))
            {
                id = l;
                return true;
            }

            if (val.TryGetValue(out int i))
            {
                id = i;
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        loopCts.Cancel();
        try
        {
            await readLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort drain.
        }

        FailAllPending(new ObjectDisposedException(nameof(ModuleJsonRpcTransport)));
        loopCts.Dispose();
        writeGate.Dispose();
    }
}
