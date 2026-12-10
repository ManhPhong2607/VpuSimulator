using VpuSimulator.Application.Interfaces.Frames;

namespace VpuSimulator.Infrastructure.Frames;

/// <summary>FR-FRM-1 bypass: không I/O, luôn dùng ảnh fallback.</summary>
public sealed class BypassFrameProvider : IFrameProvider
{
    public string Name => FrameProviderNames.Bypass;

    public ValueTask<FrameResult> AcquireAsync(FrameRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(FrameResult.Fallback);
}

