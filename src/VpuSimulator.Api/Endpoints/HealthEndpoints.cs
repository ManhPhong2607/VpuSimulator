using VpuSimulator.Api.Hosting;
using VpuSimulator.Application.Identity;

namespace VpuSimulator.Api.Endpoints;

public static class HealthEndpoints
{
    /// <summary>/healthz luôn trả 200 khi tiến trình còn phục vụ; /readyz trả 503 khi chưa sẵn sàng (FR-CTL-6).</summary>
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/healthz", (AppClock clock, TimeProvider time) =>
            Results.Ok(new { status = "healthy", uptime = clock.UptimeSeconds(time), version = "1.0.0" }));

        app.MapGet("/readyz", (IdentityLifecycleService identities) =>
        {
            var statuses = identities.GetStatuses();
            var report = ReadinessEvaluator.Evaluate(statuses);
            var body = new
            {
                status = report.IsReady ? "ready" : "not_ready",
                reasons = report.Reasons,
                identities = report.Identities,
                connected = report.Connected,
                details = statuses,
            };
            return report.IsReady
                ? Results.Ok(body)
                : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        return app;
    }
}