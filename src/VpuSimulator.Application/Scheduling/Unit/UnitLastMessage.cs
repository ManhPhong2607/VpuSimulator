namespace VpuSimulator.Application.Scheduling;

/// <summary>Bản tin data gần nhất mà một unit đã publish THÀNH CÔNG. Envelope được giữ nguyên tham chiếu (bất biến, dựng mới mỗi lần phát), serialize lúc đọc.</summary>
public sealed record UnitLastMessage(DateTimeOffset EmittedAt, string RoutingKey, object Envelope);

