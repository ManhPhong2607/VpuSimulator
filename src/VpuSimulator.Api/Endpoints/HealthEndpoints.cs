using System.Reflection;
using VpuSimulator.Api.Hosting;
using VpuSimulator.Application.Identity;

namespace VpuSimulator.Api.Endpoints;

public static class HealthEndpoints
{
    private static readonly string AppVersion = ResolveVersion();

    private static string ResolveVersion()
    {
        var assembly = typeof(HealthEndpoints).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    /// <summary>/healthz luôn trả 200 khi tiến trình còn phục vụ; /readyz trả 503 khi chưa sẵn sàng (FR-CTL-6).</summary>
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/healthz", (AppClock clock, TimeProvider time) =>
            Results.Ok(new { status = "healthy", uptime = clock.UptimeSeconds(time), version = AppVersion }));

        // /readyz không yêu cầu Bearer auth: chỉ trả tổng hợp trạng thái, không trả danh sách app_id chi tiết
        app.MapGet("/readyz", (IdentityLifecycleService identities) =>
        {
            var report = ReadinessEvaluator.Evaluate(identities.GetStatuses());
            var body = new
            {
                status = report.IsReady ? "ready" : "not_ready",
                reasons = report.Reasons,
                identities = report.Identities,
                connected = report.Connected,
            };
            return report.IsReady
                ? Results.Ok(body)
                : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        return app;
    }
}
