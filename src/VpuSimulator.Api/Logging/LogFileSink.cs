using Serilog;
using Serilog.Formatting;

namespace VpuSimulator.Api.Logging;

/// <summary>
/// FR-OBS-6: ghi log ra file, xoay vòng theo ngày và theo dung lượng.
/// SRS chỉ nói "nên xoay vòng", không nêu con số: 10 MB / 7 file là lựa chọn của dự án, đổi ở đây.
/// </summary>
public static class LogFileSink
{
    public const long DefaultSizeLimitBytes = 10L * 1024 * 1024;
    public const int DefaultRetainedFiles = 7;

    // path "logs/vpu.log" -> logs/vpu20261201.log, logs/vpu20261201_001.log ... (Serilog tự chèn ngày/số thứ tự)
    public static LoggerConfiguration AddFile(
        this LoggerConfiguration configuration,
        string path,
        ITextFormatter formatter,
        long sizeLimitBytes = DefaultSizeLimitBytes,
        int retainedFiles = DefaultRetainedFiles) =>
        configuration.WriteTo.File(
            formatter,
            path,
            fileSizeLimitBytes: sizeLimitBytes,
            rollingInterval: RollingInterval.Day,
            rollOnFileSizeLimit: true,
            retainedFileCountLimit: retainedFiles);
}

