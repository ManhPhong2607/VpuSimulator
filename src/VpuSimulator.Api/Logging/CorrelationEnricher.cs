using System.Globalization;
using Serilog.Core;
using Serilog.Events;
using VpuSimulator.Application.Scheduling;

namespace VpuSimulator.Api.Logging;

/// <summary>
/// FR-OBS-2: thêm các trường tương quan chuẩn (app_id, task, roi_id, rule, command, command_uuid) vào mọi dòng log,
/// suy ra từ các property đã có (AppId, TaskId, Unit, Command...), nên không phải sửa từng câu log.
/// request_id do RequestIdLogMiddleware đẩy vào LogContext, enricher này chỉ đọc lại để in ở chế độ text.
/// </summary>
public sealed class CorrelationEnricher(bool includeContextText) : ILogEventEnricher
{
    public void Enrich(LogEvent e, ILogEventPropertyFactory f)
    {
        var appId = Text(e, "AppId");
        var task = Text(e, "TaskId") ?? Text(e, "Task");
        var rule = Text(e, "Rule") ?? Text(e, "RuleName");
        var roi = Text(e, "RoiId");

        // Nhiều dòng log ghi "{Unit}" (UnitKey = app/task/roi/rule): tách ra để lấy cả roi_id
        if (e.Properties.TryGetValue("Unit", out var u) && u is ScalarValue sv)
        {
            if (sv.Value is UnitKey key)
            {
                appId ??= key.AppId;
                task ??= key.TaskId;
                rule ??= key.RuleName;
                roi ??= key.RoiId.ToString(CultureInfo.InvariantCulture);
            }
            else if (sv.Value is string s && s.Split('/', 4) is { Length: 4 } parts)
            {
                appId ??= parts[0];
                task ??= parts[1];
                roi ??= parts[2];
                rule ??= parts[3];
            }
        }

        // "Uuid" chỉ là uuid của lệnh khi dòng log đó cũng có "Command"
        var command = Text(e, "Command");
        var commandUuid = command is null ? null : Text(e, "Uuid");
        var requestId = Text(e, "request_id");

        Add(e, f, "app_id", appId);
        Add(e, f, "task", task);
        Add(e, f, "roi_id", roi);
        Add(e, f, "rule", rule);
        Add(e, f, "command", command);
        Add(e, f, "command_uuid", commandUuid);

        if (!includeContextText) return;

        var pairs = new List<string>();
        void Pair(string name, string? value) { if (value is not null) pairs.Add($"{name}={value}"); }
        Pair("app_id", appId); Pair("task", task); Pair("roi_id", roi); Pair("rule", rule);
        Pair("command", command); Pair("command_uuid", commandUuid); Pair("request_id", requestId);
        e.AddOrUpdateProperty(f.CreateProperty("Ctx", pairs.Count == 0 ? "" : " | " + string.Join(" ", pairs)));
    }

    private static void Add(LogEvent e, ILogEventPropertyFactory f, string name, string? value)
    {
        if (value is not null) e.AddPropertyIfAbsent(f.CreateProperty(name, value));
    }

    private static string? Text(LogEvent e, string name) =>
        e.Properties.TryGetValue(name, out var v) && v is ScalarValue sv ? sv.Value?.ToString() : null;
}

