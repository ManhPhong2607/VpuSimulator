using Serilog.Context;

namespace VpuSimulator.Api.Hosting;

/// <summary>FR-OBS-2: gắn request_id vào mọi dòng log phát sinh trong một lời gọi Control API.</summary>
public sealed class RequestIdLogMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        using (LogContext.PushProperty("request_id", context.TraceIdentifier))
            await next(context);
    }
}

