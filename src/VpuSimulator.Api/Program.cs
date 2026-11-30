using Prometheus;
using VpuSimulator.Api.Endpoints;
using VpuSimulator.Api.Hosting;
using VpuSimulator.Application.Events;

// ── 1. Đăng ký dịch vụ ─────────────────────────────────────────────────────────
var builder = WebApplication.CreateBuilder(args);

builder.AddVpuLogging();
builder.Services.AddSingleton<SseEventBus>();
builder.Services.AddVpuMessaging(builder.Configuration);
builder.Services.AddSingleton<VpuMetrics>();
builder.AddVpuApiHost();

var app = builder.Build();

// Tạo VpuMetrics ngay lúc khởi động để nó đăng ký callback cập nhật gauge trước lần scrape đầu tiên
app.Services.GetRequiredService<VpuMetrics>();

// ── 2. Pipeline ────────────────────────────────────────────────────────────────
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