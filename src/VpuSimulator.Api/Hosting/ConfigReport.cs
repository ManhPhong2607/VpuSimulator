using VpuSimulator.Application.Options;

namespace VpuSimulator.Api.Hosting;

// In kết quả kiểm tra cấu hình. Chỉ in host:port và secret đã che, không bao giờ in password/token
public static class ConfigReport
{
    public static void Write(TextWriter output, IConfiguration configuration, IReadOnlyList<string> errors)
    {
        if (errors.Count > 0)
        {
            var real = errors.Count(e => e != ConfigValidation.DeferredNote);   // ghi chú không phải lỗi
            output.WriteLine($"Cấu hình KHÔNG hợp lệ ({real} lỗi):");
            foreach (var e in errors) output.WriteLine($"  - {e}");
            return;
        }
        output.WriteLine("Cấu hình hợp lệ.");
        var messaging = configuration.GetStrict<MessagingOptions>("Messaging");
        foreach (var (name, broker) in messaging.Brokers)
            output.WriteLine($"  broker '{name}': {broker}, username={broker.Username}, password={ConfigMask.Value("Password", broker.Password)}");
        foreach (var identity in messaging.Identities)
            output.WriteLine($"  identity '{identity.AppId}': broker={identity.Broker ?? BrokerTargetOptions.DefaultName}, profile={identity.Profile ?? "(mặc định)"}");
        output.WriteLine($"  Api:Listen = {configuration["Api:Listen"] ?? "http://127.0.0.1:18080"}");
        output.WriteLine($"  Api:Token = {(string.IsNullOrEmpty(configuration["Api:Token"]) ? "(chưa đặt)" : "***")}");
    }
}

