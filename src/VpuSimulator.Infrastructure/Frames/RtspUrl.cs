using VpuSimulator.Application.Security;

namespace VpuSimulator.Infrastructure.Frames;

public static class RtspUrl
{
    /// <summary>
    /// Chỉ nhận rtsp:// và rtsps:// có host. Link lấy từ lệnh của VMS, mà ffmpeg -i đọc được cả file cục bộ
    /// và nhiều giao thức khác, nên không đưa link lạ cho ffmpeg.
    /// </summary>
    public static bool IsAcceptable(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == "rtsp" || uri.Scheme == "rtsps")
        && !string.IsNullOrEmpty(uri.Host);

    /// <summary>Che user:password trong link để ghi log: rtsp://user:pass@host/x thành rtsp://***@host/x.</summary>
    public static string Mask(string? url) => string.IsNullOrEmpty(url) ? "(trống)" : UrlMask.MaskUrl(url)!;
}