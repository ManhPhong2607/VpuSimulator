namespace VpuSimulator.Application.Options;

/// <summary>Mục Frames trong cấu hình (SRS Phụ lục A). Giá trị mặc định đúng như bảng tham số.</summary>
public sealed class FramesOptions
{
    public string Provider { get; set; } = "bypass";
    public string? TempDir { get; set; }
    public string? FixtureDir { get; set; }
    public string Timeout { get; set; } = "10s";
    public int MaxConcurrent { get; set; } = 8;
    public string ReuseWindow { get; set; } = "0s";
    public FrameFallbackOptions Fallback { get; set; } = new();
    public string? CaptureToolPath { get; set; }
}

public sealed class FrameFallbackOptions
{
    public string ObjectKey { get; set; } = "p2.jpg";
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
}

