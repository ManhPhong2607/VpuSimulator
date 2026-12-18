using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Routing;
using Prometheus;

namespace VpuSimulator.Api.Hosting;

/// <summary>
/// FR-CTL-9: đếm và đo độ trễ mọi request HTTP theo route. Nhãn route là MẪU route
/// (vd /api/v1/identities/{appId}) chứ không phải đường dẫn thật, để tập nhãn bị giới hạn:
/// đường dẫn thật chứa app_id/task id nên mỗi giá trị mới sẽ tạo một chuỗi số liệu mới.
/// </summary>
public sealed class HttpMetricsMiddleware(RequestDelegate next)
{
    public const string Server = "control";        // Control API. Listener AI (18001) sau này dùng giá trị khác
    public const string UnmatchedRoute = "other";  // không khớp route nào (file tĩnh, v.v.), gom chung một nhãn

    public static readonly Counter Requests = Metrics.CreateCounter(
        "api_requests_total", "Số request HTTP đã xử lý, theo route và mã trạng thái.",
        "server", "route", "status");

    // Bucket 1 ms đến khoảng 8 giây (gấp đôi mỗi nấc)
    public static readonly Histogram Duration = Metrics.CreateHistogram(
        "api_request_seconds", "Độ trễ xử lý request HTTP (giây), theo route.",
        new HistogramConfiguration
        {
            LabelNames = ["server", "route"],
            Buckets = Histogram.ExponentialBuckets(0.001, 2, 14),
        });

    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var failed = false;
        try
        {
            await next(context);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            var endpoint = context.GetEndpoint() ?? context.Features.Get<IExceptionHandlerFeature>()?.Endpoint;
            var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? UnmatchedRoute;
            var status = failed ? 500 : context.Response.StatusCode;

            Requests.WithLabels(Server, route, status.ToString(CultureInfo.InvariantCulture)).Inc();
            Duration.WithLabels(Server, route).Observe(Stopwatch.GetElapsedTime(started).TotalSeconds);
        }
    }
}

