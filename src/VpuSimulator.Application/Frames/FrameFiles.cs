using Microsoft.Extensions.Logging;
using VpuSimulator.Application.Interfaces.Frames;

namespace VpuSimulator.Application.Frames;

/// <summary>Xoá file frame tạm (FR-OBJ-5). Không bao giờ ném exception: xoá lỗi chỉ được ghi log.</summary>
public static class FrameFiles
{
    /// <summary>Chỉ xoá khi frame đánh dấu IsTemporary: ảnh gốc của fixture không bao giờ bị xoá.</summary>
    public static void DeleteIfTemporary(FrameResult? frame, ILogger? logger = null)
    {
        if (frame is { IsTemporary: true, FilePath: not null })
            DeleteQuietly(frame.FilePath, logger);
    }

    public static void DeleteQuietly(string? path, ILogger? logger = null)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            File.Delete(path);   // file không tồn tại thì không ném lỗi
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "Không xoá được file frame tạm {Path}", path);
        }
    }
}

