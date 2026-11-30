using VpuSimulator.Application.Security;

namespace VpuSimulator.Api.Hosting;

public static class ApiHostExtensions
{
    //Địa chỉ lắng nghe, Bearer token và Swagger của Control API
    public static WebApplicationBuilder AddVpuApiHost(this WebApplicationBuilder builder)
    {
        var listen = builder.Configuration["Api:Listen"] ?? "http://127.0.0.1:18080";
        var tokenValidator = new BearerTokenValidator(builder.Configuration["Api:Token"]);

        // NFR-SEC: không mở listener ra ngoài loopback khi chưa có token
        if (!tokenValidator.Enabled && !ListenAddress.IsLoopbackOnly(listen))
            throw new InvalidOperationException(
                $"Api:Listen='{listen}' không phải loopback nhưng chưa cấu hình Api:Token. " +
                "Đặt biến môi trường Api__Token hoặc chỉ lắng nghe 127.0.0.1.");

        builder.Services.AddSingleton(tokenValidator);
        builder.WebHost.UseUrls(listen);

        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();

        return builder;
    }
}