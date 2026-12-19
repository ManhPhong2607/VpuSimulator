using Prometheus;
using VpuSimulator.Api.Endpoints;
using VpuSimulator.Api.Hosting;
using VpuSimulator.Application.Events;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Interfaces.Frames;
using VpuSimulator.Application.Security;

// ── 0. Kiểm tra cấu hình (FR-CFG-2, FR-CFG-4) ──────────────────────────────────
// Tách cờ --check-config khỏi args TRƯỚC khi tạo builder: provider dòng lệnh của .NET
// sẽ nuốt "--check-config" như một khoá cấu hình (và có thể nuốt luôn đối số đứng sau nó).
const string CheckConfigFlag = "--check-config";
const string DryRunFlag = "--dry-run";   // NFR-USE-5: chạy không cần broker
var checkConfigOnly = args.Contains(CheckConfigFlag);
var dryRun = args.Contains(DryRunFlag);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args.Where(a => a != CheckConfigFlag && a != DryRunFlag).ToArray(),
    ContentRootPath = AppContext.BaseDirectory,
});
// Dry-run không cần broker, nên cũng không bắt người dùng khai báo Messaging:Brokers.
// Chưa có target nào thì tạo target "default" giả để các kiểm tra cấu hình hiện có vẫn đúng.
if (dryRun && !builder.Configuration.GetSection("Messaging:Brokers").GetChildren().Any())
    builder.Configuration.AddInMemoryCollection(
        new Dictionary<string, string?> { ["Messaging:Brokers:default:Host"] = "dry-run" });

var configErrors = ConfigValidation.Validate(builder.Configuration);
if (checkConfigOnly)
{
    if (dryRun) Console.Out.WriteLine("Chế độ dry-run: không kết nối broker.");
    ConfigReport.Write(Console.Out, builder.Configuration, configErrors);
    return configErrors.Count == 0 ? 0 : 1;   // 0 = hợp lệ, 1 = có lỗi
}
if (configErrors.Count > 0)
{
    ConfigReport.Write(Console.Error, builder.Configuration, configErrors);
    return 1;                                  // cấu hình sai thì không khởi động
}

// ── 1. Đăng ký dịch vụ ─────────────────────────────────────────────────────────
builder.AddVpuLogging();
builder.Services.AddSingleton(_ => new SseEventBus());   // trần mặc định 64 client
// FR-LIF-2: SRS giới hạn 5s cho phát "stop" và 5s cho đóng listener. Trần tổng của việc tắt phải đủ chứa cả hai
// khi chạy nối tiếp, nên đặt 10s (mặc định của .NET là 30s).
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(10));
builder.Services.AddVpuMessaging(builder.Configuration, dryRun);
builder.Services.AddSingleton<VpuMetrics>();
builder.AddVpuApiHost();

var app = builder.Build();
if (dryRun)
    app.Logger.LogWarning("DRY-RUN: không kết nối broker; bản tin chỉ được ghi log (xem GET /api/v1/logs; bật Log:Level=debug hoặc Log:Verbose=true để thấy). Không nhận được lệnh từ VMS.");

// FR-FRM-6: provider frame được tạo lười, nên ép tạo ngay để cấu hình hỏng làm khởi động thất bại
app.Services.GetRequiredService<IFrameProvider>();

// FR-LIF-3: kiểm tra object storage (và tạo bucket nếu chưa có) khi chế độ frame cần upload (live/fixture).
// Chế độ bypass không có ảnh thật nào cần gửi nên bỏ qua kết nối storage.
if (app.Services.GetRequiredService<FramesSettings>().Provider != FrameProviderKind.Bypass)
{
    try
    {
        await app.Services.GetRequiredService<IObjectStorageBootstrap>().EnsureBucketAsync();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex.Message);
        app.Logger.LogCritical("Khởi động thất bại: {Message}", ex.Message);
        return 1;
    }
}

// FR-OBJ-6: tạo hàng đợi upload ngay lúc khởi động, SAU khi storage đã được kiểm tra.
// Thư mục trạng thái (Upload:StatePath) hỏng thì khởi động thất bại ngay, và job còn dở của lần chạy trước được nạp lại trước khi nhận việc mới.
try
{
    app.Services.GetRequiredService<IUploadQueue>();
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    app.Logger.LogCritical("Khởi động thất bại: {Message}", ex.Message);
    return 1;
}

// Tạo VpuMetrics sau khi storage và hàng đợi upload đã sẵn sàng (VpuMetrics inject IUploadQueue)
app.Services.GetRequiredService<VpuMetrics>();

// ── 2. Pipeline ────────────────────────────────────────────────────────────────
// Thứ tự có chủ ý: metric ngoài cùng (đếm cả 401 và 500) → request_id (để dòng log lỗi có request_id)
// → bắt exception → Bearer
app.UseMiddleware<HttpMetricsMiddleware>();
app.UseMiddleware<RequestIdLogMiddleware>();
app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = ApiErrorHandler.WriteAsync });   // FR-CTL-9
app.UseMiddleware<BearerAuthMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Phục vụ Single-File Static Console nhúng sẵn
app.UseDefaultFiles();
app.UseStaticFiles();

// ── 3. Route ───────────────────────────────────────────────────────────────────
app.MapHealthEndpoints();
app.MapEventStream();
app.MapControlApiEndpoints();
app.MapMetrics();   // FR-OBS-1

// Route /api/** không tồn tại trả 404 JSON (không rơi vào SPA fallback)
app.MapFallback("/api/{**path}", () => Results.NotFound(new ErrorDto("Không có endpoint này.")));

// Lưới an toàn cuối: kiểm tra địa chỉ thực sự đang lắng nghe sau khi server khởi động. Dùng ApplicationStarted thay vì tự StartAsync để vẫn tắt/giải phóng
// qua đường chuẩn của app.Run() (identity cần được dừng có trật tự).
var exposedWithoutToken = false;
app.Lifetime.ApplicationStarted.Register(() =>
{
    if (app.Services.GetRequiredService<BearerTokenValidator>().Enabled) return;
    if (ListenAddress.IsLoopbackOnly(string.Join(';', app.Urls))) return;

    exposedWithoutToken = true;
    var message = $"Đang lắng nghe ngoài loopback ({string.Join(", ", app.Urls)}) nhưng chưa đặt Api:Token. Dừng.";
    Console.Error.WriteLine(message);
    app.Logger.LogCritical("{Message}", message);
    app.Lifetime.StopApplication();
});

app.Run();
return exposedWithoutToken ? 1 : 0;