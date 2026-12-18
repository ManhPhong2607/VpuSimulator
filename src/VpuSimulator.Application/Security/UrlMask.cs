using System.Text.RegularExpressions;

namespace VpuSimulator.Application.Security;

/// <summary>Che user:password trong URL trước khi trả ra API hoặc ghi log (NFR-SEC-1).</summary>
public static partial class UrlMask
{
    // "scheme://" (kể cả dạng JSON thoát gạch chéo: scheme:\/\/), rồi phần user:pass và dấu @
    [GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.\-]*:(?:\\?/){2})[^/\\\s""'@]+@")]
    private static partial Regex CredentialBeforeAt();

    // Bản tin bị cắt đúng giữa phần user:pass (chưa kịp tới @): vẫn che phần đã lộ ra
    [GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.\-]*:(?:\\?/){2})[^/\\\s""'@]+$")]
    private static partial Regex CredentialCutOff();

    /// <summary>
    /// Che credential trong MỘT URL: rtsp://user:pass@host/x thành rtsp://***@host/x. Chỉ nhìn phần authority
    /// (trước dấu / đầu tiên) nên '@' nằm trong path hay query không bị đụng. null hoặc rỗng trả nguyên.
    /// </summary>
    public static string? MaskUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return url;

        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return url;

        var authorityStart = schemeEnd + 3;
        var authorityEnd = url.IndexOf('/', authorityStart);
        if (authorityEnd < 0) authorityEnd = url.Length;
        if (authorityEnd <= authorityStart) return url;

        var at = url.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
        return at < 0 ? url : url[..authorityStart] + "***@" + url[(at + 1)..];
    }

    /// <summary>
    /// Che mọi "scheme://credential@" trong một đoạn văn bản bất kỳ (ví dụ preview của bản tin lỗi).
    /// Đoạn bị cắt giữa phần credential cũng được che (có thể che dư cả host bị cắt dở, chấp nhận được với log).
    /// </summary>
    public static string MaskInText(string text) =>
        CredentialCutOff().Replace(CredentialBeforeAt().Replace(text, "${scheme}***@"), "${scheme}***");
}

