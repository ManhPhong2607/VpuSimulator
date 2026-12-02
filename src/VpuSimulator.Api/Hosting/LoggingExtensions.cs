using Serilog;
using Serilog.Core;
using Serilog.Events;
using VpuSimulator.Api.Logging;
using VpuSimulator.Application.Logging;

namespace VpuSimulator.Api.Hosting;

public static class LoggingExtensions
{
    /// <summary>
    /// Cấu hình log: công tắc mức log (đổi lúc chạy, FR-OBS-2), bộ đệm cho Console, định dạng text/json,
    /// trường tương quan, và file log xoay vòng tuỳ chọn (FR-OBS-6)
    /// </summary>
    public static WebApplicationBuilder AddVpuLogging(this WebApplicationBuilder builder)
    {
        // Mức log ban đầu lấy từ Log:Level, không đặt thì là info. Giá trị sai thì dừng ngay, không bỏ qua lặng lẽ
        var levelText = builder.Configuration["Log:Level"];
        var initialLevel = LogEventLevel.Information;
        if (!string.IsNullOrWhiteSpace(levelText) && !LogLevels.TryParse(levelText, out initialLevel))
            throw new InvalidOperationException(
                $"Log:Level = '{levelText}' không hợp lệ. Chấp nhận: debug, info, warn, error.");

        var formatText = builder.Configuration["Log:Format"];
        if (!LogFormats.TryParse(formatText, out var format))
            throw new InvalidOperationException($"Log:Format = '{formatText}' không hợp lệ. Chấp nhận: text, json.");

        var file = builder.Configuration["Log:File"];   // rỗng/không đặt = không ghi file

        var levelSwitch = new LoggingLevelSwitch(initialLevel);
        var logBuffer = new LogBuffer(builder.Configuration.GetValue("Log:BufferSize", 2000));
        var runtimeLog = new RuntimeLogSettings(
            verbose: builder.Configuration.GetValue("Log:Verbose", false),
            maxBodyLog: builder.Configuration.GetValue("Log:MaxBodyLog", 4096));

        builder.Services.AddSingleton(levelSwitch);
        builder.Services.AddSingleton(logBuffer);
        builder.Services.AddSingleton(runtimeLog);

        builder.Host.UseSerilog((_, _, logging) =>
        {
            logging
                .MinimumLevel.ControlledBy(levelSwitch)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning) // giữ log request ồn ào ngoài bộ đệm
                .Enrich.FromLogContext()                                              // request_id từ middleware
                .Enrich.With(new CorrelationEnricher(includeContextText: format == LogFormat.Text));

            if (format == LogFormat.Json)
                logging.WriteTo.Console(LogFormats.CreateFormatter(format));
            else
                logging.WriteTo.Console(outputTemplate: LogFormats.TextTemplate);

            if (!string.IsNullOrWhiteSpace(file))
                logging.AddFile(file, LogFormats.CreateFormatter(format));

            logging.WriteTo.Sink(new LogBufferSink(logBuffer));
        });

        return builder;
    }
}
