namespace VpuSimulator.Infrastructure.Frames;

/// <summary>
/// Việc chụp một frame từ RTSP. Tách khỏi LiveFrameProvider để test timeout, giới hạn song song và dọn file
/// mà không cần ffmpeg thật.
/// </summary>
public interface IFrameCapturer
{
    /// <summary>
    /// Chụp đúng một frame vào outputPath. Lỗi chụp thông thường trả Failure. Bị huỷ thì phải dừng việc
    /// đang làm (kill tiến trình) rồi ném OperationCanceledException.
    /// </summary>
    Task<CaptureResult> CaptureAsync(string rtspUrl, string outputPath, CancellationToken cancellationToken);
}

public sealed record CaptureResult(bool Ok, string? Detail = null)
{
    public static CaptureResult Success { get; } = new(true);
    public static CaptureResult Failure(string detail) => new(false, detail);
}

