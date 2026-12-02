using System.Text.Json;
using VpuSimulator.Application.Events;

namespace VpuSimulator.Api.Endpoints;

public static class StreamEndpoints
{
    /// <summary>Server-Sent Events chuẩn hoá theo contract: đẩy sự kiện tới client, không cần polling (FR-CTL-2).</summary>
    public static IEndpointRouteBuilder MapEventStream(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/stream", async (HttpContext ctx, SseEventBus bus, CancellationToken ct) =>
        {
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            using var sub = bus.Subscribe(out var reader);
            await ctx.Response.Body.FlushAsync(ct);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        var ev = await reader.ReadAsync(timeoutCts.Token);
                        await ctx.Response.WriteAsync(
                            $"event: {ev.Type}\ndata: {JsonSerializer.Serialize(ev.Data)}\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // Quá 5s không có sự kiện -> gửi heartbeat giữ kết nối
                        var hb = new { type = "heartbeat", timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                        await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize(hb)}\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // client ngắt kết nối
            }
        });

        return app;
    }
}