using System.Collections.Concurrent;
using System.Threading.Channels;

namespace VpuSimulator.Application.Events;

public sealed record SseEvent(string Type, object Data);

//Bộ phát sự kiện thời gian thực qua SSE cho Console
public sealed class SseEventBus
{
    /// <summary>Trần mặc định số kết nối SSE đồng thời.</summary>
    public const int DefaultMaxSubscribers = 64;

    private readonly ConcurrentDictionary<Guid, Channel<SseEvent>> _subscribers = new();
    // Chỉ dùng để việc "kiểm đếm rồi thêm" là một thao tác không bị xen kẽ
    private readonly object _admission = new();

    public SseEventBus(int maxSubscribers = DefaultMaxSubscribers)
    {
        if (maxSubscribers <= 0) throw new ArgumentOutOfRangeException(nameof(maxSubscribers), "Phải lớn hơn 0.");
        MaxSubscribers = maxSubscribers;
    }

    public int MaxSubscribers { get; }

    // true khi có ít nhất một client SSE đang nghe. Nơi phát dùng để bỏ qua việc dựng dữ liệu khi k có ai nhận
    public bool HasSubscribers => !_subscribers.IsEmpty;

    /// <summary>
    /// Đăng ký một client. Trả null (và reader không dùng được) khi đã đủ MaxSubscribers; bên gọi phải trả 503.
    /// </summary>
    public IDisposable? TrySubscribe(out ChannelReader<SseEvent> reader, int capacity = 256)
    {
        var channel = Channel.CreateBounded<SseEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        var id = Guid.NewGuid();

        lock (_admission)
        {
            if (_subscribers.Count >= MaxSubscribers)
            {
                reader = default!;
                return null;
            }
            _subscribers[id] = channel;
        }

        reader = channel.Reader;
        return new Subscription(this, id, channel.Writer);
    }

    /// <summary>Như TrySubscribe nhưng ném lỗi khi đầy. Dành cho nơi không có cách nào từ chối nhẹ nhàng.</summary>
    public IDisposable Subscribe(out ChannelReader<SseEvent> reader, int capacity = 256) =>
        TrySubscribe(out reader, capacity)
        ?? throw new InvalidOperationException($"Đã đủ {MaxSubscribers} client SSE.");

    public void Publish(string type, object data)
    {
        if (!HasSubscribers) return;
        var ev = new SseEvent(type, data);
        foreach (var (_, ch) in _subscribers)
        {
            ch.Writer.TryWrite(ev);
        }
    }

    private sealed class Subscription(SseEventBus bus, Guid id, ChannelWriter<SseEvent> writer) : IDisposable
    {
        public void Dispose()
        {
            if (bus._subscribers.TryRemove(id, out _))
            {
                writer.TryComplete();
            }
        }
    }
}
