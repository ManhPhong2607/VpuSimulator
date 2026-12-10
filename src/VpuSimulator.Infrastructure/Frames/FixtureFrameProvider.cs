using VpuSimulator.Application.Interfaces.Frames;

namespace VpuSimulator.Infrastructure.Frames;

/// <summary>
/// FR-FRM-1 fixture: phát lại xoay vòng các ảnh .jpg/.jpeg/.png trong một thư mục. Danh sách ảnh được quét MỘT lần
/// lúc khởi động (sắp xếp theo tên để thứ tự ổn định). Trả đường dẫn ảnh GỐC với IsTemporary=false,
/// nên không bao giờ có chuyện xoá ảnh gốc. An toàn khi nhiều luồng gọi cùng lúc.
/// </summary>
public sealed class FixtureFrameProvider : IFrameProvider
{
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png"];

    private readonly IReadOnlyList<string> _images;
    private long _next = -1;   // Interlocked.Increment trả 0 ở lần gọi đầu

    public FixtureFrameProvider(IReadOnlyList<string> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count == 0) throw new ArgumentException("Fixture cần ít nhất một ảnh.", nameof(images));
        _images = images;
    }

    public string Name => FrameProviderNames.Fixture;

    public ValueTask<FrameResult> AcquireAsync(FrameRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < _images.Count; attempt++)
        {
            var n = Interlocked.Increment(ref _next);
            var path = _images[(int)(n % _images.Count)];
            if (File.Exists(path))
                return ValueTask.FromResult(new FrameResult(FrameOutcome.Success, path, IsTemporary: false));
        }

        return ValueTask.FromResult(new FrameResult(FrameOutcome.Error));
    }

    /// <summary>Ảnh trong thư mục (không đệ quy), sắp xếp theo đường dẫn.</summary>
    public static IReadOnlyList<string> FindImages(string directory) =>
        Directory.EnumerateFiles(directory)
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToArray();
}

