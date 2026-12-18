using Microsoft.AspNetCore.Diagnostics;
using VpuSimulator.Api.Endpoints;
using VpuSimulator.Application.Interfaces.Metrics;

namespace VpuSimulator.Api.Hosting;

/// <summary>
/// FR-CTL-9: lỗi chưa được xử lý trong handler trả JSON {"error": ...} theo quy ước của API, dịch vụ vẫn chạy.
/// Thông báo chung chung, KHÔNG lộ nội dung exception (có thể chứa đường dẫn, địa chỉ nội bộ); chi tiết nằm trong log,
/// tra bằng request_id.
/// </summary>
public static class ApiErrorHandler
{
    public static async Task WriteAsync(HttpContext context)
    {
        var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;

        int status;
        string message;
        if (error is BadHttpRequestException bad)
        {
            // Body JSON hỏng, body vượt giới hạn...: lỗi của client, không phải lỗi nội bộ. Ở môi trường Development
            // ASP.NET ném exception này thay vì tự trả mã, nên phải đổi lại cho đúng 4xx thay vì để thành 500.
            status = bad.StatusCode;
            message = status == StatusCodes.Status413PayloadTooLarge
                ? "Body yêu cầu vượt giới hạn kích thước."
                : "Yêu cầu không hợp lệ.";
        }
        else
        {
            status = StatusCodes.Status500InternalServerError;
            message = $"Lỗi nội bộ. Xem log với request_id = {context.TraceIdentifier}.";
            context.RequestServices.GetService<ISimulatorMetrics>()?.PanicRecovered("http");
        }

        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new ErrorDto(message));
    }
}

