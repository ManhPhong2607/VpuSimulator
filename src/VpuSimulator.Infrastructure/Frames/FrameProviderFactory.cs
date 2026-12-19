using Microsoft.Extensions.Logging;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Interfaces.Frames;

namespace VpuSimulator.Infrastructure.Frames;

public static class FrameProviderFactory
{
    private static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);

    /// <summary>
    /// FR-FRM-6: phần kiểm tra khi khởi động. Chỉ đọc hoặc chạy `ffmpeg -version`
    /// nên check-config dùng được. Việc tạo thư mục tạm nằm ở Create
    /// </summary>
    public static IReadOnlyList<string> Check(FramesSettings settings)
    {
        var errors = new List<string>();

        if (settings.Provider == FrameProviderKind.Fixture)
        {
            var dir = settings.EffectiveFixtureDir!;   // TryResolve đã bảo đảm không rỗng
            if (!Directory.Exists(dir))
                errors.Add($"Frames:FixtureDir = '{dir}': thư mục không tồn tại.");
            else if (FixtureFrameProvider.FindImages(dir).Count == 0)
                errors.Add($"Frames:FixtureDir = '{dir}': không có ảnh .jpg/.jpeg/.png nào.");
        }

        if (settings.Provider == FrameProviderKind.Live)
        {
            var tool = settings.EffectiveCaptureTool;
            var problem = FfmpegCapturer.Probe(tool);
            if (problem is not null)
                errors.Add($"Frames:CaptureToolPath = '{tool}': {problem} Hãy cài ffmpeg hoặc đặt đường dẫn đầy đủ.");

            var tempDir = settings.EffectiveTempDir;
            if (File.Exists(tempDir))
                errors.Add($"Frames:TempDir = '{tempDir}': đây là một file, cần là thư mục.");
        }

        return errors;
    }

    /// <summary>Tạo provider theo cấu hình; không dùng được thì ném lỗi để khởi động thất bại.</summary>
    public static IFrameProvider Create(FramesSettings settings, ILogger? logger = null)
    {
        var errors = Check(settings);
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Chế độ frame không dùng được:" + Environment.NewLine + string.Join(Environment.NewLine, errors));

        return settings.Provider switch
        {
            FrameProviderKind.Bypass => new BypassFrameProvider(),
            FrameProviderKind.Fixture => new FixtureFrameProvider(FixtureFrameProvider.FindImages(settings.EffectiveFixtureDir!)),
            FrameProviderKind.Live => CreateLive(settings, logger),
            _ => throw new NotSupportedException($"Chế độ frame '{settings.Provider}' chưa được cài đặt."),
        };
    }

    private static LiveFrameProvider CreateLive(FramesSettings settings, ILogger? logger)
    {
        var dir = settings.EffectiveTempDir;
        try
        {
            // Thử ghi thật: thư mục tồn tại chưa chắc đã ghi được
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $"vpu-frame-probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException(
                $"Frames:TempDir = '{dir}': không tạo hoặc không ghi được ({ex.Message}).", ex);
        }

        SweepStale(dir, StaleTempAge, logger);

        return new LiveFrameProvider(
            new FfmpegCapturer(settings.EffectiveCaptureTool), dir, settings.Timeout, settings.MaxConcurrent, logger);
    }

    /// <summary>
    /// Xoá file frame tạm còn sót từ lần chạy trước (crash). Chỉ xoá file vpu-frame-*.jpg cũ hơn olderThan,
    /// nên không đụng file đang dùng của một tiến trình khác dùng chung thư mục.
    /// </summary>
    public static int SweepStale(string directory, TimeSpan olderThan, ILogger? logger = null)
    {
        var deleted = 0;
        var cutoff = DateTime.UtcNow - olderThan;
        foreach (var file in Directory.EnumerateFiles(directory, "vpu-frame-*.jpg"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.LogWarning(ex, "Không dọn được file frame tạm cũ {Path}", file);
            }
        }

        if (deleted > 0) logger?.LogInformation("Đã dọn {Count} file frame tạm cũ trong {Dir}", deleted, directory);
        return deleted;
    }
}
