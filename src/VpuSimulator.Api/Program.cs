using Prometheus;
using VpuSimulator.Api.Endpoints;
using VpuSimulator.Api.Hosting;
using VpuSimulator.Application.Events;
using VpuSimulator.Application.Interfaces.Frames;

// ── 0. Kiểm tra cấu hình (FR-CFG-2, FR-CFG-4) ──────────────────────────────────
// Tách cờ --check-config khỏi args TRƯỚC khi tạo builder: provider dòng lệnh của .NET
// sẽ nuốt "--check-config" như một khoá cấu hình (và có thể nuốt luôn đối số đứng sau nó).
const string CheckConfigFlag = "--check-config";
const string DryRunFlag = "--dry-run";   // NFR-USE-5: chạy không cần broker
var checkConfigOnly = args.Contains(CheckConfigFlag);
var dryRun = args.Contains(DryRunFlag);
var builder = WebApplication.CreateBuilder(args.Where(a => a != CheckConfigFlag && a != DryRunFlag).ToArray());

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
    return configErrors.Count == 0 ? 0 : 1;   // 0 = hợp lệ, 1 = có lỗi (SRS không quy định mã thoát, đây là quy ước của tôi)
}
if (configErrors.Count > 0)
{
    ConfigReport.Write(Console.Error, builder.Configuration, configErrors);
    return 1;                                  // cấu hình sai thì không khởi động
}

// ── 1. Đăng ký dịch vụ ─────────────────────────────────────────────────────────
builder.AddVpuLogging();
builder.Services.AddSingleton<SseEventBus>();
builder.Services.AddVpuMessaging(builder.Configuration, dryRun);
builder.Services.AddSingleton<VpuMetrics>();
builder.AddVpuApiHost();

var app = builder.Build();
if (dryRun)
    app.Logger.LogWarning("DRY-RUN: không kết nối broker; bản tin chỉ được ghi log (xem GET /api/v1/logs; bật Log:Level=debug hoặc Log:Verbose=true để thấy). Không nhận được lệnh từ VMS.");

// Tạo VpuMetrics ngay lúc khởi động để nó đăng ký callback cập nhật gauge trước lần scrape đầu tiên
app.Services.GetRequiredService<VpuMetrics>();
// FR-FRM-6: provider frame được tạo lười, nên ép tạo ngay để cấu hình hỏng làm khởi động thất bại
app.Services.GetRequiredService<IFrameProvider>();

// ── 2. Pipeline ────────────────────────────────────────────────────────────────
app.UseMiddleware<RequestIdLogMiddleware>();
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

app.Run();
return 0;   