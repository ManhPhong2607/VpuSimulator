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
    public static string Mask(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "(trống)";

        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return url;

        var authorityStart = schemeEnd + 3;
        var authorityEnd = url.IndexOf('/', authorityStart);
        if (authorityEnd < 0) authorityEnd = url.Length;
        if (authorityEnd <= authorityStart) return url;

        var at = url.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
        return at < 0 ? url : url[..authorityStart] + "***@" + url[(at + 1)..];
    }
}