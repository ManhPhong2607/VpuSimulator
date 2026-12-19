using Microsoft.Extensions.Logging;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Interfaces.Frames;

namespace VpuSimulator.Infrastructure.Frames;

public enum FrameModeOutcome
{
    Done,                  // đã đổi
    Unchanged,             // đang ở chế độ đó rồi
    Invalid,               // giá trị lạ hoặc chế độ không dùng được (Errors nêu lý do)
    StorageUnavailable,    // object storage không truy cập được
}

public sealed record FrameModeResult(FrameModeOutcome Outcome, string Provider, IReadOnlyList<string>? Errors = null);

/// <summary>
/// Đổi chế độ frame lúc chạy. Mỗi lần đổi đi qua các bước kiểm như lúc khởi động (FR-FRM-6, FR-LIF-3): chế độ mới phải
/// dùng được thì mới thay; lỗi ở bất kỳ bước nào thì giữ nguyên provider cũ. Các lần đổi chạy tuần tự.
/// Cấu hình phụ (FixtureDir, TempDir, Timeout, CaptureToolPath...) lấy từ cấu hình lúc khởi động.
/// </summary>
public sealed class FrameModeService(
    SwitchableFrameProvider provider,
    FramesSettings baseSettings,
    IObjectStorageBootstrap storage,
    ILogger? logger = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Tên chế độ đang chạy: bypass, fixture hoặc live.</summary>
    public string Current => provider.Name;

    public async Task<FrameModeResult> SwitchAsync(string? requested, CancellationToken cancellationToken = default)
    {
        if (!TryParse(requested, out var kind))
        {
            return Invalid($"provider = '{requested}': không hợp lệ, chấp nhận live, fixture, bypass.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var target = NameOf(kind);
            if (provider.Name == target)
            {
                return new FrameModeResult(FrameModeOutcome.Unchanged, target);
            }

            var settings = baseSettings with { Provider = kind };

            // Kiểm thuần tuý trước, rồi kiểm có chạm môi trường (ffmpeg -version chờ tối đa 5 giây nên chạy ngoài luồng gọi)
            IReadOnlyList<string> errors = StaticErrors(settings);
            if (errors.Count == 0)
            {
                errors = await Task.Run(() => FrameProviderFactory.Check(settings), cancellationToken).ConfigureAwait(false);
            }

            if (errors.Count > 0)
            {
                return new FrameModeResult(FrameModeOutcome.Invalid, provider.Name, errors);
            }

            // Chế độ cần upload (fixture, live) thì storage phải dùng được, và bucket được tạo nếu chưa có (như lúc khởi động)
            if (kind != FrameProviderKind.Bypass)
            {
                try
                {
                    await storage.EnsureBucketAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return new FrameModeResult(FrameModeOutcome.StorageUnavailable, provider.Name, [ex.Message]);
                }
            }

            IFrameProvider next;
            try
            {
                next = await Task.Run(() => FrameProviderFactory.Create(settings, logger), cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                return Invalid(ex.Message);
            }

            var old = provider.Replace(next);
            logger?.LogInformation("Frame mode: {Old} → {New}", old.Name, next.Name);
            return new FrameModeResult(FrameModeOutcome.Done, next.Name);
        }
        finally
        {
            _gate.Release();
        }
    }

    private FrameModeResult Invalid(string message) =>
        new(FrameModeOutcome.Invalid, provider.Name, [message]);

    // Các điều kiện chỉ phụ thuộc cấu hình (cùng luật với FramesSettings.TryResolve nhưng áp cho chế độ đích)
    private static List<string> StaticErrors(FramesSettings settings)
    {
        var found = new List<string>();
        if (settings.Provider == FrameProviderKind.Fixture && string.IsNullOrWhiteSpace(settings.FixtureDir))
        {
            found.Add("Frames:FixtureDir chưa được cấu hình lúc khởi động, không chuyển sang fixture được.");
        }

        if (settings.Provider == FrameProviderKind.Live && settings.ReuseWindow > TimeSpan.Zero)
        {
            found.Add($"Frames:ReuseWindow = '{settings.ReuseWindow}': chế độ live chưa hỗ trợ dùng lại frame, hãy đặt 0s.");
        }

        return found;
    }

    private static bool TryParse(string? text, out FrameProviderKind kind)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case FrameProviderNames.Bypass:
                kind = FrameProviderKind.Bypass;
                return true;
            case FrameProviderNames.Fixture:
                kind = FrameProviderKind.Fixture;
                return true;
            case FrameProviderNames.Live:
                kind = FrameProviderKind.Live;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static string NameOf(FrameProviderKind kind) => kind switch
    {
        FrameProviderKind.Bypass => FrameProviderNames.Bypass,
        FrameProviderKind.Fixture => FrameProviderNames.Fixture,
        _ => FrameProviderNames.Live,
    };
}

