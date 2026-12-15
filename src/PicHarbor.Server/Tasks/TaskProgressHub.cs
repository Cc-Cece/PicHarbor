using System.Collections.Concurrent;
using System.Threading.Channels;

namespace PicHarbor.Server.Tasks;

/// <summary>
/// Thread-safe broadcast hub for streaming <see cref="TaskProgressEvent"/> instances to WebSocket clients.
/// Slow or disconnected clients are dropped without affecting running tasks.
/// </summary>
public sealed class TaskProgressHub
{
    private readonly ConcurrentDictionary<Guid, Channel<TaskProgressEvent>> subscribers = new();

    public (Guid Id, ChannelReader<TaskProgressEvent> Reader) Subscribe()
    {
        Guid id = Guid.NewGuid();
        var channel = Channel.CreateBounded<TaskProgressEvent>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        subscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (subscribers.TryRemove(id, out Channel<TaskProgressEvent>? channel))
        {
            channel.Writer.TryComplete();
        }
    }

    public void Publish(TaskProgressEvent progressEvent)
    {
        foreach (Channel<TaskProgressEvent> channel in subscribers.Values)
        {
            channel.Writer.TryWrite(progressEvent);
        }
    }
}
