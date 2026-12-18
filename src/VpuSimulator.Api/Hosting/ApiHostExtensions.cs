using VpuSimulator.Application.Options;
using VpuSimulator.Application.Security;

namespace VpuSimulator.Api.Hosting;

public static class ApiHostExtensions
{
    //Địa chỉ lắng nghe, Bearer token và Swagger của Control API
    public static WebApplicationBuilder AddVpuApiHost(this WebApplicationBuilder builder)
    {
        var listen = builder.Configuration["Api:Listen"] ?? "http://127.0.0.1:18080";
        var tokenValidator = new BearerTokenValidator(builder.Configuration["Api:Token"]);

        // NFR-SEC: không mở listener ra ngoài loopback khi chưa có token, bất kể địa chỉ khai báo ở đâu
        if (!tokenValidator.Enabled)
        {
            var exposed = ApiListenCheck.NonLoopback(builder.Configuration);
            if (exposed.Count > 0)
                throw new InvalidOperationException(
                    $"{string.Join(", ", exposed.Select(e => $"{e.Key}='{e.Url}'"))} không phải loopback nhưng chưa cấu hình Api:Token. " +
                    "Đặt biến môi trường Api__Token hoặc chỉ lắng nghe 127.0.0.1.");
        }

        // giới hạn kích thước body. Kestrel trả 413 khi vượt
        if (!LimitsSettings.TryResolve(builder.Configuration.GetStrict<LimitsOptions>("Limits"), out var limits, out var limitErrors))
            throw new InvalidOperationException(
                "Cấu hình Limits không hợp lệ:" + Environment.NewLine + string.Join(Environment.NewLine, limitErrors));
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = limits.MaxRequestBodyBytes);

        builder.Services.AddSingleton(tokenValidator);
        builder.WebHost.UseUrls(listen);

        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();

        return builder;
    }
}