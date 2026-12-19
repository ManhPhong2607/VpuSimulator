using VpuSimulator.Api.Logging;
using VpuSimulator.Application.Configuration;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Identity;
using VpuSimulator.Application.Options;
using VpuSimulator.Application.Scheduling;
using VpuSimulator.Application.Security;
using VpuSimulator.Application.Upload;
using VpuSimulator.Infrastructure.Frames;

namespace VpuSimulator.Api.Hosting;

/// <summary>
/// Điểm gom duy nhất: trả MỌI lỗi cấu hình (hình dạng + ngữ nghĩa). Rỗng = hợp lệ
/// Không mở kết nối, không đọc file ngoài cấu hình, không tác dụng phụ (FR-CFG-4)
/// </summary>
public static class ConfigValidation
{
    public const string DeferredNote =
        "Các kiểm tra ngữ nghĩa của Messaging/Scheduler/Profiles/Frames/ObjectStore/Upload sẽ chạy sau khi sửa các lỗi trên.";

    // Trần của Log:BufferSize: LogBuffer cấp phát ngay một mảng cỡ này
    private const int MaxLogBufferSize = 100_000;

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

        // LogBuffer(capacity) ném lỗi khi < 1 và cấp phát ngay mảng cỡ capacity: kiểm ở đây để --check-config bắt được
        var bufferText = configuration["Log:BufferSize"];
        if (!string.IsNullOrWhiteSpace(bufferText)
            && (!int.TryParse(bufferText, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var bufferSize)
                || bufferSize < 1 || bufferSize > MaxLogBufferSize))
            errors.Add($"Log:BufferSize = '{bufferText}': phải là số nguyên trong [1, {MaxLogBufferSize}].");

        var maxBodyLogText = configuration["Log:MaxBodyLog"];
        if (!string.IsNullOrWhiteSpace(maxBodyLogText)
            && (!int.TryParse(maxBodyLogText, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var maxBodyLog)
                || maxBodyLog < 0))
            errors.Add($"Log:MaxBodyLog = '{maxBodyLogText}': phải là số nguyên ≥ 0.");

        // Không chỉ Api:Listen, mọi endpoint cấu hình (kể cả Kestrel:Endpoints) đều phải là loopback khi chưa có token
        if (string.IsNullOrEmpty(configuration["Api:Token"]))
        {
            foreach (var (key, url) in ApiListenCheck.NonLoopback(configuration))
                errors.Add($"{key} = '{url}': không phải loopback nhưng chưa đặt Api:Token (biến môi trường Api__Token).");
        }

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

            // Simulation:* ngoài seed/profile: fixed values, xác suất follow-up, giới hạn correlation
            if (!SimulationTuning.TryResolve(simulation, out _, out var tuningErrors))
                errors.AddRange(tuningErrors);

            // Frames (FR-FRM-6): phần thuần tuý trước, phần cần đọc đĩa (fixture) sau
            var framesOptions = configuration.GetStrict<FramesOptions>("Frames");
            if (FramesSettings.TryResolve(framesOptions, out var frameSettings, out var frameErrors))
                errors.AddRange(FrameProviderFactory.Check(frameSettings));
            else
                errors.AddRange(frameErrors);

            if (!ObjectStoreSettings.TryResolve(
                    configuration.GetStrict<ObjectStoreOptions>("ObjectStore"), out _, out var storeErrors))
                errors.AddRange(storeErrors);
            if (!UploadSettings.TryResolve(
                    configuration.GetStrict<UploadOptions>("Upload"), out _, out var uploadErrors))
                errors.AddRange(uploadErrors);

            //các trần an toàn. Cấu hình khai báo sẵn cũng phải tuân theo, không có đường vòng qua file cấu hình
            if (LimitsSettings.TryResolve(configuration.GetStrict<LimitsOptions>("Limits"), out var limits, out var limitErrors))
            {
                if (messaging.Identities.Count > limits.MaxIdentities)
                    errors.Add($"Messaging:Identities có {messaging.Identities.Count} identity, vượt Limits:MaxIdentities = {limits.MaxIdentities}.");

                for (var i = 0; i < messaging.Identities.Count; i++)
                {
                    var hb = messaging.Identities[i].Heartbeat;
                    // ≤ 0 nghĩa là 30s (quy tắc hiện có), nên chỉ giá trị DƯƠNG nhỏ hơn sàn mới là lỗi
                    if (DurationParser.TryParse(hb, out var parsed) && parsed > TimeSpan.Zero && parsed < limits.MinHeartbeat)
                        errors.Add($"Messaging:Identities:{i}:Heartbeat = '{hb}': nhỏ hơn Limits:MinHeartbeat = {limits.MinHeartbeat.TotalMilliseconds:0.###} ms.");
                }
            }
            else
            {
                errors.AddRange(limitErrors);
            }

            if (SimulationSettings.TryResolve(scheduler, simulation, profiles, out var settings, out var settingsErrors))
            {
                for (var i = 0; i < messaging.Identities.Count; i++)
                {
                    var p = messaging.Identities[i].Profile;
                    if (!string.IsNullOrWhiteSpace(p) && !settings.Profiles.ContainsKey(p))
                        errors.Add($"Messaging:Identities:{i}:Profile = '{p}': profile không tồn tại. " +
                                   $"Hiện có: {string.Join(", ", settings.Profiles.Keys)}.");
                }

                // Profile khai báo trong cấu hình cũng phải tuân sàn interval và trần số profile
                if (limits is not null)
                {
                    if (settings.Profiles.Count > limits.MaxProfiles)
                        errors.Add($"Profiles có {settings.Profiles.Count} profile (tính cả normal và storm), vượt Limits:MaxProfiles = {limits.MaxProfiles}.");

                    foreach (var profile in settings.Profiles.Values)
                    {
                        if (profile.Interval < limits.MinProfileInterval)
                            errors.Add($"Profiles:{profile.Name}:Interval = {profile.Interval.TotalSeconds:0.######} s: nhỏ hơn Limits:MinProfileInterval = {limits.MinProfileInterval.TotalMilliseconds:0.###} ms.");
                        if (profile.RampPeakRate() is { } peak && 1d / peak < limits.MinProfileInterval.TotalSeconds)
                            errors.Add($"Profiles:{profile.Name}: ramp có tốc độ tối đa {peak:0.######} tick/s (mỗi {1000d / peak:0.######} ms một tick), nhỏ hơn Limits:MinProfileInterval = {limits.MinProfileInterval.TotalMilliseconds:0.###} ms.");
                    }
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

