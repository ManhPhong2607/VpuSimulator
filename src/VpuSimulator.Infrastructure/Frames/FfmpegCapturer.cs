using System.ComponentModel;
using System.Diagnostics;

namespace VpuSimulator.Infrastructure.Frames;

/// <summary>
/// Chụp một frame bằng ffmpeg qua TCP. Tham số đưa qua ArgumentList (không qua shell), nên link RTSP
/// không thể chèn thêm lệnh.
/// </summary>
public sealed class FfmpegCapturer(string toolPath) : IFrameCapturer
{
    private const int MaxDetailChars = 300;

    public static IReadOnlyList<string> BuildArguments(string rtspUrl, string outputPath) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin",
        "-rtsp_transport", "tcp",       // IF-RTSP: RTSP qua TCP
        "-i", rtspUrl,
        "-frames:v", "1",               // đúng một frame
        "-q:v", "2",                    // chất lượng JPEG cao (lựa chọn của tôi)
        "-y", outputPath,
    ];

    public async Task<CaptureResult> CaptureAsync(string rtspUrl, string outputPath, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(toolPath)
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in BuildArguments(rtspUrl, outputPath))
            info.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = info };
        process.Start();   // không tìm thấy công cụ thì ném Win32Exception, provider đổi thành outcome Error

        // Đọc stderr song song để ffmpeg không bị nghẽn khi đầy bộ đệm
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            try { await stderr.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception) { /* chỉ chờ ống đóng; kết quả không còn cần */ }
            throw;
        }

        var text = await stderr.ConfigureAwait(false);
        return process.ExitCode == 0
            ? CaptureResult.Success
            : CaptureResult.Failure($"ffmpeg thoát với mã {process.ExitCode}: {Shorten(text)}");
    }

    /// <summary>Chạy `công cụ -version`. Trả null nếu chạy được, ngược lại là lý do (dùng cho kiểm tra khởi động).</summary>
    public static string? Probe(string toolPath)
    {
        try
        {
            var info = new ProcessStartInfo(toolPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            info.ArgumentList.Add("-version");

            using var process = Process.Start(info);
            if (process is null) return "không khởi động được tiến trình.";

            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                Kill(process);
                return "không phản hồi sau 5 giây.";
            }

            return process.ExitCode == 0 ? null : $"thoát với mã {process.ExitCode} khi chạy -version.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return $"không chạy được ({ex.Message}).";
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // đã thoát đúng lúc: không còn gì để kill
        }
    }

    private static string Shorten(string text)
    {
        var oneLine = string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return oneLine.Length <= MaxDetailChars ? oneLine : oneLine[..MaxDetailChars] + "…";
    }
}

