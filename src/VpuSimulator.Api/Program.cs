using Prometheus;
using VpuSimulator.Api.Endpoints;
using VpuSimulator.Api.Hosting;
using VpuSimulator.Application.Events;

// ── 0. Kiểm tra cấu hình (FR-CFG-2, FR-CFG-4) ──────────────────────────────────
// Tách cờ --check-config khỏi args TRƯỚC khi tạo builder: provider dòng lệnh của .NET
// sẽ nuốt "--check-config" như một khoá cấu hình (và có thể nuốt luôn đối số đứng sau nó).
const string CheckConfigFlag = "--check-config";
var checkConfigOnly = args.Contains(CheckConfigFlag);
var builder = WebApplication.CreateBuilder(args.Where(a => a != CheckConfigFlag).ToArray());

var configErrors = ConfigValidation.Validate(builder.Configuration);
if (checkConfigOnly)
{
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
builder.Services.AddVpuMessaging(builder.Configuration);
builder.Services.AddSingleton<VpuMetrics>();
builder.AddVpuApiHost();

var app = builder.Build();

// Tạo VpuMetrics ngay lúc khởi động để nó đăng ký callback cập nhật gauge trước lần scrape đầu tiên
app.Services.GetRequiredService<VpuMetrics>();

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