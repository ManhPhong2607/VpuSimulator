using VpuSimulator.Api.Logging;
using VpuSimulator.Application.Configuration;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Options;
using VpuSimulator.Application.Scheduling;
using VpuSimulator.Application.Security;
using VpuSimulator.Infrastructure.Frames;

namespace VpuSimulator.Api.Hosting;

/// <summary>
/// Điểm gom duy nhất: trả MỌI lỗi cấu hình (hình dạng + ngữ nghĩa). Rỗng = hợp lệ
/// Không mở kết nối, không đọc file ngoài cấu hình, không tác dụng phụ (FR-CFG-4)
/// </summary>
public static class ConfigValidation
{
    public const string DeferredNote =
        "Các kiểm tra ngữ nghĩa của Messaging/Scheduler/Profiles/Frames sẽ chạy sau khi sửa các lỗi trên.";
    public static IReadOnlyList<string> Validate(IConfiguration configuration)
    {
        var errors = new List<string>(ConfigShapeChecker.Check(configuration));
        var shapeOk = errors.Count == 0;

        // Các kiểm tra không cần bind: luôn chạy để báo đủ lỗi cùng lúc
        var level = configuration["Log:Level"];
        if (!string.IsNullOrWhiteSpace(level) && !LogLevels.TryParse(level, out _))
            errors.Add($"Log:Level = '{level}': không hợp lệ, chấp nhận debug, info, warn, error.");

        var formatText = configuration["Log:Format"];
        if (!LogFormats.TryParse(formatText, out _))
            errors.Add($"Log:Format = '{formatText}': không hợp lệ, chấp nhận text hoặc json.");

        var logFile = configuration["Log:File"];
        if (!string.IsNullOrWhiteSpace(logFile))
        {
            try
            {
                if (Directory.Exists(Path.GetFullPath(logFile)))
                    errors.Add($"Log:File = '{logFile}': là một thư mục, cần đường dẫn tới file (ví dụ logs/vpu.log).");
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                errors.Add($"Log:File = '{logFile}': đường dẫn không hợp lệ ({ex.Message}).");
            }
        }

        var listen = configuration["Api:Listen"] ?? "http://127.0.0.1:18080";
        if (string.IsNullOrEmpty(configuration["Api:Token"]) && !ListenAddress.IsLoopbackOnly(listen))
            errors.Add($"Api:Listen = '{listen}': không phải loopback nhưng chưa đặt Api:Token (biến môi trường Api__Token).");

        // Các kiểm tra cần bind chỉ chạy khi hình dạng đúng, vì bind sai kiểu sẽ cho kết quả vô nghĩa
        if (!shapeOk)
        {
            errors.Add(DeferredNote);
            return errors;
        }

        try
        {
            var messaging = configuration.GetStrict<MessagingOptions>("Messaging");
            var scheduler = configuration.GetStrict<SchedulerOptions>("Scheduler");
            var simulation = configuration.GetStrict<SimulationOptions>("Simulation");
            var profiles = configuration.GetStrict<Dictionary<string, ProfileOptions>>("Profiles");

            errors.AddRange(MessagingConfigValidator.Validate(messaging));

            // Frames (FR-FRM-6): phần thuần tuý trước, phần cần đọc đĩa (fixture) sau
            var framesOptions = configuration.GetStrict<FramesOptions>("Frames");
            if (FramesSettings.TryResolve(framesOptions, out var frameSettings, out var frameErrors))
                errors.AddRange(FrameProviderFactory.Check(frameSettings));
            else
                errors.AddRange(frameErrors);

            if (SimulationSettings.TryResolve(scheduler, simulation, profiles, out var settings, out var settingsErrors))
            {
                for (var i = 0; i < messaging.Identities.Count; i++)
                {
                    var p = messaging.Identities[i].Profile;
                    if (!string.IsNullOrWhiteSpace(p) && !settings.Profiles.ContainsKey(p))
                        errors.Add($"Messaging:Identities:{i}:Profile = '{p}': profile không tồn tại. " +
                                   $"Hiện có: {string.Join(", ", settings.Profiles.Keys)}.");
                }
            }
            else
            {
                errors.AddRange(settingsErrors);
            }
        }
        catch (InvalidOperationException ex)
        {
            errors.Add(ex.Message);   // lưới an toàn: binder còn ném lỗi mà checker chưa lường được
        }

        return errors;
    }
}

