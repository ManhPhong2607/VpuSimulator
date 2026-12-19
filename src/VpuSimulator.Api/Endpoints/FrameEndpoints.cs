using System.Text.Json.Serialization;
using VpuSimulator.Infrastructure.Frames;

namespace VpuSimulator.Api.Endpoints;

public sealed record SetFrameProviderRequest(
    [property: JsonPropertyName("provider")] string? Provider);

public static partial class ControlApiEndpoints
{
    private static async Task<IResult> PutFrameProvider(
        FrameModeService frames,
        ILoggerFactory loggerFactory,
        SetFrameProviderRequest? body,
        CancellationToken cancellationToken)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Provider))
        {
            return Results.BadRequest(new ErrorDto("Thiếu trường bắt buộc: provider."));
        }

        var result = await frames.SwitchAsync(body.Provider, cancellationToken);
        switch (result.Outcome)
        {
            case FrameModeOutcome.Done:
            case FrameModeOutcome.Unchanged:
                loggerFactory.CreateLogger("ControlApi").LogInformation(
                    "Control API: PUT /frames/provider, chế độ frame là {Provider} (đổi: {Changed})",
                    result.Provider, result.Outcome == FrameModeOutcome.Done);
                return Results.Ok(new { provider = result.Provider, changed = result.Outcome == FrameModeOutcome.Done });

            case FrameModeOutcome.Invalid:
                return Results.BadRequest(new ErrorDto(string.Join("; ", result.Errors ?? [])));

            default:
                return Results.Json(
                    new ErrorDto("Object storage không truy cập được, giữ chế độ frame hiện tại: "
                                 + string.Join("; ", result.Errors ?? [])),
                    statusCode: StatusCodes.Status502BadGateway);
        }
    }
}

