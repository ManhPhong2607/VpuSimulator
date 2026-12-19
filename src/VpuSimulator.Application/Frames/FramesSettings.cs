using System.Diagnostics.CodeAnalysis;
using VpuSimulator.Application.Identity;
using VpuSimulator.Application.Options;

namespace VpuSimulator.Application.Frames;

public enum FrameProviderKind { Bypass, Live, Fixture }

public sealed record FrameFallback(string ObjectKey, int Width, int Height);

/// <summary>
/// Cấu hình Frames đã kiểm tra và đổi sang kiểu chặt. Chỉ kiểm tra thuần tuý (không chạm đĩa):
/// phần cần đọc thư mục fixture nằm ở FrameProviderFactory.Check. Gom MỌI lỗi một lần (FR-CFG-2).
/// </summary>
public sealed record FramesSettings(
    FrameProviderKind Provider,
    string? TempDir,
    string? FixtureDir,
    TimeSpan Timeout,
    int MaxConcurrent,
    TimeSpan ReuseWindow,
    FrameFallback Fallback,
    string? CaptureToolPath)
{
    //Thư mục tạm mặc định khi Frames:TempDir để trống 
    public static string DefaultTempDir => Path.Combine(Path.GetTempPath(), "vpu-simulator", "frames");

    public const string DefaultCaptureTool = "ffmpeg";

    public string EffectiveTempDir => TempDir is null ? DefaultTempDir : ResolveDir(TempDir);
    public string? EffectiveFixtureDir => FixtureDir is null ? null : ResolveDir(FixtureDir);
    public string EffectiveCaptureTool => CaptureToolPath ?? DefaultCaptureTool;

    // Đường dẫn tương đối tính từ thư mục chứa app, không phải thư mục làm việc hiện tại (khác nhau khi
    // chạy từ shortcut hay làm Windows service). Đường dẫn tuyệt đối giữ nguyên. Không chạm đĩa.
    private static string ResolveDir(string path) => Path.GetFullPath(path.Trim(), AppContext.BaseDirectory);

    public static bool TryResolve(
        FramesOptions options,
        [NotNullWhen(true)] out FramesSettings? settings,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(options);
        var found = new List<string>();

        var provider = FrameProviderKind.Bypass;
        switch (string.IsNullOrWhiteSpace(options.Provider) ? "bypass" : options.Provider.Trim().ToLowerInvariant())
        {
            case "bypass":
                provider = FrameProviderKind.Bypass;
                break;
            case "fixture":
                provider = FrameProviderKind.Fixture;
                if (string.IsNullOrWhiteSpace(options.FixtureDir))
                    found.Add("Frames:FixtureDir: bắt buộc khi Frames:Provider = fixture.");
                break;
            case "live":
                provider = FrameProviderKind.Live;
                break;
            default:
                found.Add($"Frames:Provider = '{options.Provider}': không hợp lệ, chấp nhận live, fixture, bypass.");
                break;
        }

        var timeout = Duration(options.Timeout, "Frames:Timeout", allowZero: false);
        var reuse = Duration(options.ReuseWindow, "Frames:ReuseWindow", allowZero: true);

        if (provider == FrameProviderKind.Live && reuse > TimeSpan.Zero)
            found.Add($"Frames:ReuseWindow = '{options.ReuseWindow}': chế độ live chưa hỗ trợ dùng lại frame, hãy đặt 0s.");

        if (options.MaxConcurrent <= 0)
            found.Add($"Frames:MaxConcurrent = {options.MaxConcurrent}: phải > 0.");

        var fallback = options.Fallback ?? new FrameFallbackOptions();
        if (string.IsNullOrWhiteSpace(fallback.ObjectKey))
            found.Add("Frames:Fallback:ObjectKey: không được để trống.");
        if (fallback.Width <= 0)
            found.Add($"Frames:Fallback:Width = {fallback.Width}: phải > 0.");
        if (fallback.Height <= 0)
            found.Add($"Frames:Fallback:Height = {fallback.Height}: phải > 0.");

        errors = found;
        if (found.Count > 0)
        {
            settings = null;
            return false;
        }

        settings = new FramesSettings(
            provider,
            Blank(options.TempDir),
            Blank(options.FixtureDir),
            timeout,
            options.MaxConcurrent,
            reuse,
            new FrameFallback(fallback.ObjectKey, fallback.Width, fallback.Height),
            Blank(options.CaptureToolPath));
        return true;

        TimeSpan Duration(string? text, string key, bool allowZero)
        {
            if (!DurationParser.TryParse(text, out var value))
            {
                found.Add($"{key} = '{text}': thời lượng không hợp lệ, ví dụ 500ms, 10s, 1m.");
                return TimeSpan.Zero;
            }

            if (allowZero ? value < TimeSpan.Zero : value <= TimeSpan.Zero)
                found.Add($"{key} = '{text}': phải {(allowZero ? "≥ 0" : "> 0")}.");
            return value;
        }

        static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }
}

