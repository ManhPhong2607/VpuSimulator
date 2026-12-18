using System.Collections.Concurrent;
using VpuSimulator.Application.Interfaces.Metrics;

namespace VpuSimulator.Application.Commands;

//Tên các bộ đếm xử lý lệnh (SRS FR-CMD-3, 9, 10, 11, 12). Control API và /metrics đọc qua CommandStats.Snapshot
public static class CommandStatNames
{
    public const string Malformed = "commands_malformed";           //Lệnh sai định dạng (FR-CMD-9)
    public const string Unknown = "commands_unknown";               //Lệnh không xác định (FR-CMD-10)
    public const string Failed = "commands_failed";                 //Handler ném exception ngoài dự kiến
    public const string TasksFailed = "tasks_failed";               //Task bị từ chối và nhận status failed
    public const string TasksSkippedNoId = "tasks_skipped_no_id";   //Phần tử task thiếu task id nên bị bỏ qua 
    public const string UpdatesIgnoredNotRunning = "updates_ignored_not_running";   //cntrl-task / update-task cho task không đang chạy 
    public const string ControlWordUnsupported = "control_words_unsupported";       //cntrl-task có control-word khác reload
    public const string LimitExceeded = "limit_exceeded";   // task bị từ chối vì vượt Limits:MaxTasksPerIdentity / MaxRulesPerTask
    public static string RuleUnsupported(string ruleName) => $"rules_unsupported:{ruleName}";   //Rule bị bỏ vì tên chưa hỗ trợ, đếm riêng theo tên
}

//Bộ đếm trong bộ nhớ, an toàn khi gọi từ nhiều luồng
public sealed class CommandStats
{
    // Tên rule do VMS gửi nên phải có trần, cả số lượng lẫn độ dài
    public const int MaxDistinctRuleNames = 64;
    public const int MaxRuleNameLength = 64;
    public const string OtherRuleName = "_other";

    private readonly ConcurrentDictionary<string, long> _counts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ruleNames = new(StringComparer.Ordinal);
    private readonly object _ruleNamesGate = new();
    private readonly ISimulatorMetrics _metrics;

    public CommandStats(ISimulatorMetrics? metrics = null)
    {
        _metrics = metrics ?? NullSimulatorMetrics.Instance;
    }

    public void Increment(string name, long by = 1) =>
        _counts.AddOrUpdate(name, by, (_, current) => current + by);

    public long Get(string name) => _counts.TryGetValue(name, out var value) ? value : 0;

    public IReadOnlyDictionary<string, long> Snapshot() => new Dictionary<string, long>(_counts);

    //Lệnh hoặc phần tử bị từ chối: tăng bộ đếm cũ (cho /status) và báo metrics theo identity
    public void Reject(string appId, string statName)
    {
        Increment(statName);
        _metrics.CommandRejected(appId, ReasonOf(statName));
    }

    // Rule chưa hỗ trợ bị bỏ: đếm riêng theo tên (đã giới hạn), đồng thời báo metrics
    public void RuleSkipped(string appId, string ruleName)
    {
        var bounded = BoundRuleName(ruleName);
        Increment(CommandStatNames.RuleUnsupported(bounded));
        _metrics.RuleSkipped(appId, bounded);
    }

    // Cắt tên quá dài; tên mới vượt trần số tên khác nhau thì gom vào "_other". Tên đã biết luôn giữ nguyên
    private string BoundRuleName(string ruleName)
    {
        var name = ruleName.Length > MaxRuleNameLength ? ruleName[..MaxRuleNameLength] : ruleName;
        lock (_ruleNamesGate)
        {
            if (_ruleNames.Contains(name))
            {
                return name;
            }

            if (_ruleNames.Count >= MaxDistinctRuleNames)
            {
                return OtherRuleName;
            }

            _ruleNames.Add(name);
            return name;
        }
    }

    //Handler xử lý xong lệnh mà không ném exception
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
