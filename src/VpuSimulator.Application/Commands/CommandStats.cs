using System.Collections.Concurrent;
using VpuSimulator.Application.Interfaces.Metrics;

namespace VpuSimulator.Application.Commands;

/// <summary>Tên các bộ đếm xử lý lệnh (SRS FR-CMD-3, 9, 10, 11, 12). Control API và /metrics đọc qua CommandStats.Snapshot</summary>
public static class CommandStatNames
{
    public const string Malformed = "commands_malformed";           //Lệnh sai định dạng (FR-CMD-9)
    public const string Unknown = "commands_unknown";               //Lệnh không xác định (FR-CMD-10)
    public const string Failed = "commands_failed";                 //Handler ném exception ngoài dự kiến
    public const string TasksFailed = "tasks_failed";               //Task bị từ chối và nhận status failed
    public const string TasksSkippedNoId = "tasks_skipped_no_id";   //Phần tử task thiếu task id nên bị bỏ qua 
    public const string UpdatesIgnoredNotRunning = "updates_ignored_not_running";   //cntrl-task / update-task cho task không đang chạy 
    public const string ControlWordUnsupported = "control_words_unsupported";       //cntrl-task có control-word khác reload
    public static string RuleUnsupported(string ruleName) => $"rules_unsupported:{ruleName}";   //Rule bị bỏ vì tên chưa hỗ trợ, đếm riêng theo tên
}

/// <summary>Bộ đếm trong bộ nhớ, an toàn khi gọi từ nhiều luồng.</summary>
public sealed class CommandStats
{
    private readonly ConcurrentDictionary<string, long> _counts = new(StringComparer.Ordinal);
    private readonly ISimulatorMetrics _metrics;

    public CommandStats(ISimulatorMetrics? metrics = null)
    {
        _metrics = metrics ?? NullSimulatorMetrics.Instance;
    }

    public void Increment(string name, long by = 1) =>
        _counts.AddOrUpdate(name, by, (_, current) => current + by);

    public long Get(string name) => _counts.TryGetValue(name, out var value) ? value : 0;

    public IReadOnlyDictionary<string, long> Snapshot() => new Dictionary<string, long>(_counts);

    /// <summary>Lệnh hoặc phần tử bị từ chối: tăng bộ đếm cũ (cho /status) và báo metrics theo identity.</summary>
    public void Reject(string appId, string statName)
    {
        Increment(statName);
        _metrics.CommandRejected(appId, ReasonOf(statName));
    }

    /// <summary>Rule chưa hỗ trợ bị bỏ: đếm riêng theo tên như trước, đồng thời báo metrics.</summary>
    public void RuleSkipped(string appId, string ruleName)
    {
        Increment(CommandStatNames.RuleUnsupported(ruleName));
        _metrics.RuleSkipped(appId, ruleName);
    }

    /// <summary>Handler xử lý xong lệnh mà không ném exception.</summary>
    public void Handled(string appId, string command) => _metrics.CommandHandled(appId, command);

    // Nhãn reason của commands_rejected_total: tên ngắn, ổn định, không lẫn tiền tố "commands_"
    private static string ReasonOf(string statName) => statName switch
    {
        CommandStatNames.Malformed => "malformed",
        CommandStatNames.Unknown => "unknown_command",
        CommandStatNames.Failed => "handler_error",
        CommandStatNames.TasksFailed => "task_rejected",
        CommandStatNames.TasksSkippedNoId => "task_no_id",
        CommandStatNames.UpdatesIgnoredNotRunning => "task_not_running",
        CommandStatNames.ControlWordUnsupported => "control_word_unsupported",
        _ => statName,
    };
}
