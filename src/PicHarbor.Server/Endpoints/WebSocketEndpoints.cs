using System.Net.WebSockets;
using System.Text.Json;
using PicHarbor.Server.Tasks;

namespace PicHarbor.Server.Endpoints;

public static class WebSocketEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapWebSocketEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.Map("/api/ws/progress", async (
            HttpContext context,
            TaskProgressHub hub,
            ServerTaskManager taskManager) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(ApiError.Payload("WEBSOCKET_REQUIRED", "WebSocket upgrade required."));
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            var (subId, reader) = hub.Subscribe();
            using var disconnectCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

            try
            {
                // Send current task snapshots immediately upon connect.
                foreach (ServerTaskStatus task in taskManager.ListTasks())
                {
                    var initial = new TaskProgressEvent(
                        Type: "task.progress",
                        Timestamp: DateTimeOffset.UtcNow,
                        TaskId: task.TaskId,
                        Kind: task.Kind,
                        State: task.State,
                        PlannedCount: task.PlannedCount,
                        CompletedCount: task.CompletedCount,
                        CopiedCount: task.CopiedCount,
                        SkippedCount: task.SkippedCount,
                        FailedCount: task.FailedCount,
                        TotalBytes: task.TotalBytes,
                        BytesTransferred: task.BytesTransferred,
                        CurrentItem: task.CurrentItem,
                        ErrorCode: task.ErrorCode,
                        ErrorMessage: task.ErrorMessage,
                        SpeedBytesPerSecond: task.SpeedBytesPerSecond,
                        SupportsPause: task.SupportsPause);
                    await SendJsonAsync(socket, initial, disconnectCts.Token);
                }

                // Monitor client close frames concurrently so disconnect terminates cleanly without touching any task.
                Task receiveLoop = DrainClientUntilCloseAsync(socket, disconnectCts);

                await foreach (TaskProgressEvent evt in reader.ReadAllAsync(disconnectCts.Token))
                {
                    if (socket.State != WebSocketState.Open)
                    {
                        break;
                    }

                    await SendJsonAsync(socket, evt, disconnectCts.Token);
                }

                await receiveLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (WebSocketException)
            {
            }
            finally
            {
                hub.Unsubscribe(subId);
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    try
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
                    }
                    catch
                    {
                    }
                }
            }
        });

        return endpoints;
    }

    private static async Task SendJsonAsync(WebSocket socket, TaskProgressEvent payload, CancellationToken ct)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task DrainClientUntilCloseAsync(WebSocket socket, CancellationTokenSource disconnectCts)
    {
        byte[] buffer = new byte[256];
        try
        {
            while (socket.State == WebSocketState.Open && !disconnectCts.IsCancellationRequested)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, disconnectCts.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    disconnectCts.Cancel();
                    break;
                }
            }
        }
        catch
        {
            disconnectCts.Cancel();
        }
    }
}
