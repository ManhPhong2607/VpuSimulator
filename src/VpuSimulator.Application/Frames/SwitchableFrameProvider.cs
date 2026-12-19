using VpuSimulator.Application.Interfaces.Frames;

namespace VpuSimulator.Application.Frames;

/// <summary>
/// Provider frame có thể đổi lúc chạy mà không cần khởi động lại. Emitter giữ một tham chiếu cố định tới đối tượng này,
/// còn provider bên trong được thay bằng Replace. Provider cũ không bị Dispose: các lần chụp đang dở vẫn chạy xong
/// (LiveFrameProvider cố ý không có Dispose, FixtureFrameProvider và BypassFrameProvider không giữ tài nguyên).
/// </summary>
public sealed class SwitchableFrameProvider : IFrameProvider
{
    private IFrameProvider _current;

    public SwitchableFrameProvider(IFrameProvider initial)
    {
        ArgumentNullException.ThrowIfNull(initial);
        _current = initial;
    }

    public string Name => Volatile.Read(ref _current).Name;

    public ValueTask<FrameResult> AcquireAsync(FrameRequest request, CancellationToken cancellationToken) =>
        Volatile.Read(ref _current).AcquireAsync(request, cancellationToken);

    /// <summary>Thay provider và trả provider cũ. Các lần AcquireAsync sau đó dùng provider mới.</summary>
    public IFrameProvider Replace(IFrameProvider next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return Interlocked.Exchange(ref _current, next);
    }
}

