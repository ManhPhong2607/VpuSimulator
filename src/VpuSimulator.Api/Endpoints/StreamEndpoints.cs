using System.Text.Json;
using VpuSimulator.Application.Events;

namespace VpuSimulator.Api.Endpoints;

public static class StreamEndpoints
{
    /// <summary>Server-Sent Events chuẩn hoá theo contract: đẩy sự kiện tới client, không cần polling (FR-CTL-2).</summary>
    public static IEndpointRouteBuilder MapEventStream(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/stream", async (
            HttpContext ctx, SseEventBus bus, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            //đủ số client thì từ chối ngay, trước khi gửi bất kỳ header SSE nào
            using var sub = bus.TrySubscribe(out var reader);
            if (sub is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                ctx.Response.Headers.RetryAfter = "5";
                await ctx.Response.WriteAsJsonAsync(
                    new ErrorDto($"Đã đủ {bus.MaxSubscribers} kết nối SSE. Đóng bớt tab Console rồi thử lại."), ct);
                return;
            }

            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";

            // ngoài việc client ngắt (ct), còn phải dừng khi ứng dụng bắt đầu tắt, nếu không
            // mỗi tab Console đang mở sẽ giữ Kestrel chờ tới hết ShutdownTimeout
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
            var token = linked.Token;

            try
            {
                await ctx.Response.Body.FlushAsync(token);
                while (!token.IsCancellationRequested)
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        var ev = await reader.ReadAsync(timeoutCts.Token);
                        await ctx.Response.WriteAsync(
                            $"event: {ev.Type}\ndata: {JsonSerializer.Serialize(ev.Data)}\n\n", token);
                        await ctx.Response.Body.FlushAsync(token);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        // Quá 5s không có sự kiện -> gửi heartbeat giữ kết nối
                        var hb = new { type = "heartbeat", timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                        await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize(hb)}\n\n", token);
                        await ctx.Response.Body.FlushAsync(token);
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                // client ngắt kết nối, hoặc ứng dụng đang tắt, hoặc mạng đứt giữa chừng khi ghi
            }
        });

        return app;
    }
}
