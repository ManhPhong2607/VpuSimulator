using Serilog;
using Serilog.Core;
using Serilog.Events;
using VpuSimulator.Api.Logging;
using VpuSimulator.Application.Logging;

namespace VpuSimulator.Api.Hosting;

public static class LoggingExtensions
{
    /// <summary>
    /// Cấu hình log: công tắc mức log (đổi lúc chạy, FR-OBS-2), bộ đệm cho Console, và Serilog
    /// Sau này ghi file log sẽ thêm đây
    /// </summary>
    public static WebApplicationBuilder AddVpuLogging(this WebApplicationBuilder builder)
    {
        // Mức log ban đầu lấy từ Log:Level, không đặt thì là info. Giá trị sai thì dừng ngay, không bỏ qua lặng lẽ
        var levelText = builder.Configuration["Log:Level"];
        var initialLevel = LogEventLevel.Information;
        if (!string.IsNullOrWhiteSpace(levelText) && !LogLevels.TryParse(levelText, out initialLevel))
            throw new InvalidOperationException(
                $"Log:Level = '{levelText}' không hợp lệ. Chấp nhận: debug, info, warn, error.");

        var levelSwitch = new LoggingLevelSwitch(initialLevel);
        var logBuffer = new LogBuffer(builder.Configuration.GetValue("Log:BufferSize", 2000));
        var runtimeLog = new RuntimeLogSettings(
            verbose: builder.Configuration.GetValue("Log:Verbose", false),
            maxBodyLog: builder.Configuration.GetValue("Log:MaxBodyLog", 4096));

        builder.Services.AddSingleton(levelSwitch);
        builder.Services.AddSingleton(logBuffer);
        builder.Services.AddSingleton(runtimeLog);

        builder.Host.UseSerilog((_, _, logging) => logging
            .MinimumLevel.ControlledBy(levelSwitch)
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning) // giữ log request ồn ào ngoài bộ đệm
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .WriteTo.Sink(new LogBufferSink(logBuffer)));

        return builder;
    }
}