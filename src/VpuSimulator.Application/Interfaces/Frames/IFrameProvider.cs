namespace VpuSimulator.Application.Interfaces.Frames;

/// <summary>
/// Nguồn frame cho sự kiện. Mỗi chế độ (bypass / fixture / live) là một cài đặt
/// AcquireAsync KHÔNG được ném exception vì lỗi chụp: trả Fallback hoặc Error để sự kiện vẫn được phát
/// </summary>
public interface IFrameProvider
{
    string Name { get; }

    ValueTask<FrameResult> AcquireAsync(FrameRequest request, CancellationToken cancellationToken);
}

//Frame được chụp cho ai: identity, task, nguồn (uuid của task) và link RTSP của task
public sealed record FrameRequest(string AppId, string TaskId, string SourceUuid, string? RtspUrl);

public enum FrameOutcome { Success, Fallback, Error }

/// <summary>
/// FilePath: ảnh lấy được (null khi dùng ảnh fallback). IsTemporary: true nghĩa là bên dùng phải xoá file sau khi
/// xong việc; ảnh gốc của fixture luôn là false
/// </summary>
public sealed record FrameResult(FrameOutcome Outcome, string? FilePath = null, bool IsTemporary = false)
{
    public static FrameResult Fallback { get; } = new(FrameOutcome.Fallback);
}

public static class FrameProviderNames
{
    public const string Bypass = "bypass";
    public const string Fixture = "fixture";
    public const string Live = "live";
}

public static class FrameOutcomeLabel
{
    public const string Success = "success";
    public const string Fallback = "fallback";
    public const string Error = "error";

    public static string Of(FrameOutcome outcome) => outcome switch
    {
        FrameOutcome.Success => Success,
        FrameOutcome.Fallback => Fallback,
        _ => Error,
    };
}

