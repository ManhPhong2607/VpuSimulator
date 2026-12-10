using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Interfaces.Frames;

namespace VpuSimulator.Infrastructure.Frames;

/// <summary>
/// Chế độ live: chụp một frame từ camera RTSP. Quy tắc:
/// - Tối đa MaxConcurrent lần chụp cùng lúc (IF-RTSP). Chờ chỗ và chụp dùng CHUNG một timeout, nên một lần lấy frame
///   không bao giờ chặn unit quá Frames:Timeout.
/// - Chụp lỗi/quá hạn thì trả Fallback, sự kiện vẫn được phát (FR-FRM-3). Ngoại lệ bất ngờ thì trả Error.
/// - Mọi đường thoát (lỗi, quá hạn, bị huỷ) đều xoá file đang dở: chỉ khi thành công file mới được trao cho bên gọi
///   (IsTemporary = true, bên gọi phải xoá).
/// Cố ý không implement IDisposable: Dispose semaphore lúc tắt máy có thể làm Release trong finally ném lỗi.
/// </summary>
public sealed class LiveFrameProvider : IFrameProvider
{
    private readonly IFrameCapturer _capturer;
    private readonly string _tempDir;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _slots;
    private readonly ILogger? _logger;
    // Task đang lỗi liên tục: chỉ cảnh báo ở lần lỗi đầu tiên, báo lại khi chụp được. Số phần tử tối đa bằng số task.
    private readonly ConcurrentDictionary<string, byte> _failing = new();

    public LiveFrameProvider(IFrameCapturer capturer, string tempDir, TimeSpan timeout, int maxConcurrent, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(capturer);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempDir);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxConcurrent, 0);

        _capturer = capturer;
        _tempDir = tempDir;
        _timeout = timeout;
        _slots = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        _logger = logger;
    }

    public string Name => FrameProviderNames.Live;

    public async ValueTask<FrameResult> AcquireAsync(FrameRequest request, CancellationToken cancellationToken)
    {
        if (!RtspUrl.IsAcceptable(request.RtspUrl))
        {
            NoteFailure(request, "task không có link RTSP hợp lệ (cần rtsp:// hoặc rtsps://)");
            return FrameResult.Fallback;
        }

        var url = request.RtspUrl!;
        var path = Path.Combine(_tempDir, $"vpu-frame-{Guid.NewGuid():N}.jpg");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        var gotSlot = false;
        try
        {
            await _slots.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            gotSlot = true;

            var result = await _capturer.CaptureAsync(url, path, timeoutCts.Token).ConfigureAwait(false);
            if (result.Ok && HasContent(path))
            {
                NoteSuccess(request);
                return new FrameResult(FrameOutcome.Success, path, IsTemporary: true);
            }

            FrameFiles.DeleteQuietly(path, _logger);
            NoteFailure(request, result.Ok
                ? "ffmpeg chạy xong nhưng không tạo ra ảnh"
                : Redact(result.Detail, url));
            return FrameResult.Fallback;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Chỉ timeout nội bộ kích hoạt (không phải tắt máy hay gỡ unit): chờ slot hoặc chụp quá hạn
            FrameFiles.DeleteQuietly(path, _logger);
            NoteFailure(request, $"quá {_timeout.TotalSeconds:0.#} giây (chờ chỗ hoặc chụp)");
            return FrameResult.Fallback;
        }
        catch (OperationCanceledException)
        {
            FrameFiles.DeleteQuietly(path, _logger);
            throw;
        }
        catch (Exception ex)
        {
            FrameFiles.DeleteQuietly(path, _logger);
            _logger?.LogWarning(ex, "Frame live ({Who}, {Url}): lỗi bất ngờ, dùng ảnh fallback",
                Who(request), RtspUrl.Mask(url));
            return new FrameResult(FrameOutcome.Error);
        }
        finally
        {
            if (gotSlot) _slots.Release();
        }
    }

    private static bool HasContent(string path) => new FileInfo(path) is { Exists: true, Length: > 0 };

    private static string Who(FrameRequest request) => $"{request.AppId}/{request.TaskId}";

    private static string Redact(string? detail, string url) =>
        (detail ?? "không rõ lý do").Replace(url, RtspUrl.Mask(url), StringComparison.Ordinal);

    private void NoteSuccess(FrameRequest request)
    {
        if (_failing.TryRemove(Who(request), out _))
            _logger?.LogInformation("Frame live ({Who}): chụp lại được sau lỗi trước đó", Who(request));
    }

    private void NoteFailure(FrameRequest request, string reason)
    {
        var who = Who(request);
        if (_failing.TryAdd(who, 0))
            _logger?.LogWarning("Frame live ({Who}, {Url}): {Reason}; dùng ảnh fallback (các lần lỗi tiếp theo chỉ ghi Debug)",
                who, RtspUrl.Mask(request.RtspUrl), reason);
        else
            _logger?.LogDebug("Frame live ({Who}): {Reason}; dùng ảnh fallback", who, reason);
    }
}

