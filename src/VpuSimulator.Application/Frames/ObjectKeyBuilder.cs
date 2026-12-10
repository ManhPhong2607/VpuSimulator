using System.Globalization;
using System.Text;
using VpuSimulator.Domain.Events;

namespace VpuSimulator.Application.Frames;

/// <summary>
/// Dựng object key của ảnh theo IF-S3-3:
/// {source}/{yyyyMMdd}/{HH}/{r1}_{TOKEN}_{r2}_{object_label}_U_{yyyyMMdd}_{HHmmss}_{event_key}.jpg
/// Hàm thuần tuý (không đọc đồng hồ, không I/O), bộ ngẫu nhiên do bên gọi đưa vào để test được.
/// </summary>
public static class ObjectKeyBuilder
{
    public const string RecognitionToken = "RECOGNITION";
    public const string DefaultToken = "CROSSLINE";
    private const int RandomMax = 100000;   // r1, r2 trong [1, 100000] (IF-S3-3)

    /// <summary>Tiền tố của key: uuid của task, thiếu thì task id (SRS không nói gì, đây là lựa chọn của tôi).</summary>
    public static string SourceSegment(string? streamUuid, string taskId) =>
        Safe(string.IsNullOrWhiteSpace(streamUuid) ? taskId : streamUuid, "unknown");

    /// <summary>TOKEN theo IF-S3-3: vio_type_str, RECOGNITION, hoặc mã sự cố.</summary>
    public static string TokenOf(RuleOutputEvent ev) => ev switch
    {
        RecognitionEvent => RecognitionToken,
        ViolationEvent v => Safe(v.VioTypeStr, DefaultToken),
        AbnormalEvent a => a.IncidentType switch
        {
            16777216 => "RUNNING",
            262144 => "FIRE",
            524288 => "SMOKE",
            131072 => "CROWDING",
            33554432 => "LOITERING",
            _ => DefaultToken,   // virtual fence (incident_type null) và mã không rõ
        },
        _ => throw new ArgumentException($"Loại sự kiện {ev.GetType().Name} không có ảnh.", nameof(ev)),
    };

    /// <summary>Key cho một sự kiện đã dựng xong (FR-FRM-9: chốt key sau khi tạo sự kiện).</summary>
    public static string ForEvent(RuleOutputEvent ev, string sourceSegment, Random random)
    {
        ArgumentNullException.ThrowIfNull(ev);
        ArgumentNullException.ThrowIfNull(random);

        var label = ev switch
        {
            RecognitionEvent r => r.ObjectLabel,
            ViolationEvent v => v.ObjectLabel,
            AbnormalEvent a => a.ObjectLabel,
            _ => throw new ArgumentException($"Loại sự kiện {ev.GetType().Name} không có ảnh.", nameof(ev)),
        };

        return Build(
            sourceSegment,
            ev.EndTime ?? ev.StartTime,
            random.Next(1, RandomMax + 1),
            TokenOf(ev),
            random.Next(1, RandomMax + 1),
            Safe(label, "unknown"),
            Safe(ev.EventKey, "noevent"));
    }

    public static string Build(string sourceSegment, DateTimeOffset time, int r1, string token, int r2,
        string objectLabel, string eventKey)
    {
        // Luôn UTC (DR-1) và luôn InvariantCulture: máy đặt lịch Phật giáo (th-TH) sẽ in năm 2569 nếu không ép
        var utc = time.UtcDateTime;
        var day = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var hour = utc.ToString("HH", CultureInfo.InvariantCulture);
        var second = utc.ToString("HHmmss", CultureInfo.InvariantCulture);

        return $"{sourceSegment}/{day}/{hour}/{r1}_{token}_{r2}_{objectLabel}_U_{day}_{second}_{eventKey}.jpg";
    }

    /// <summary>Giữ A-Z a-z 0-9 . _ -, ký tự khác thành '_'. Rỗng thì dùng fallback. ".", ".." thành "_".</summary>
    private static string Safe(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;

        var sb = new StringBuilder(value.Length);
        foreach (var c in value.Trim())
        {
            var ok = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-';
            sb.Append(ok ? c : '_');
        }

        var s = sb.ToString();
        return s.All(c => c == '.') ? "_" : s;
    }
}

