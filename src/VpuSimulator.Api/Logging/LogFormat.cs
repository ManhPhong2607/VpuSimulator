using Serilog.Formatting;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;

namespace VpuSimulator.Api.Logging;

public enum LogFormat { Text, Json }

/// <summary>log.format (SRS Phụ lục A): json | text, mặc định text.</summary>
public static class LogFormats
{
    // {Ctx} do CorrelationEnricher điền (rỗng nếu dòng log không có trường tương quan nào)
    public const string TextTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{Ctx}{NewLine}{Exception}";

    // Rỗng/không đặt = text. Giá trị khác text/json trả false (không bỏ qua lặng lẽ).
    public static bool TryParse(string? text, out LogFormat format)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case null or "" or "text": format = LogFormat.Text; return true;
            case "json": format = LogFormat.Json; return true;
            default: format = default; return false;
        }
    }

    public static ITextFormatter CreateFormatter(LogFormat format) => format == LogFormat.Json
        ? new RenderedCompactJsonFormatter()
        : new MessageTemplateTextFormatter(TextTemplate);
}

