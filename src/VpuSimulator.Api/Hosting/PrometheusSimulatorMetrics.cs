using System.Collections.Concurrent;
using Prometheus;
using VpuSimulator.Application.Interfaces.Metrics;
using VpuSimulator.Application.Scheduling;
using VpuSimulator.Domain;
using VpuSimulator.Domain.RuleContracts;

namespace VpuSimulator.Api.Hosting;

/// <summary>Cài đặt ISimulatorMetrics bằng prometheus-net. Counter nằm ở cấp toàn hệ thống nên không giảm khi gỡ unit.</summary>
public sealed class PrometheusSimulatorMetrics : ISimulatorMetrics
{
    private readonly Counter _eventsEmitted = Metrics.CreateCounter(
        "events_emitted_total", "Số sự kiện đã phát thành công.", "app_id", "task", "rule", "group");

    private readonly Counter _generationOutcomes = Metrics.CreateCounter(
        "generation_outcomes_total", "Kết quả mỗi lần tạo payload.", "app_id", "rule", "outcome");

    private readonly Counter _ticksSkipped = Metrics.CreateCounter(
        "ticks_skipped_total", "Số tick bị bỏ hoặc bị lùi.", "app_id", "rule", "reason");

    private readonly Counter _commandsHandled = Metrics.CreateCounter(
        "commands_handled_total", "Số lệnh VMS đã xử lý.", "app_id", "command");

    private readonly Counter _commandsRejected = Metrics.CreateCounter(
        "commands_rejected_total", "Số lệnh hoặc phần tử lệnh bị từ chối.", "app_id", "reason");

    private readonly Counter _rulesSkipped = Metrics.CreateCounter(
        "rules_skipped_total", "Số rule bị bỏ vì chưa hỗ trợ.", "app_id", "rule_name");

    private readonly Counter _panicsRecovered = Metrics.CreateCounter(
        "panics_recovered_total", "Số lỗi nghiêm trọng đã được bắt.", "site");

    private readonly Counter _publishFailures = Metrics.CreateCounter(
        "publish_failures_total", "Số lần publish tới broker thất bại.", "app_id", "kind");

    private readonly Counter _brokerReconnects = Metrics.CreateCounter(
        "broker_reconnects_total", "Số lần kết nối lại broker, theo kết quả.", "app_id", "result");

    private readonly Counter _correlationEvicted = Metrics.CreateCounter(
        "correlation_evicted_total", "Số mục correlation bị loại.", "app_id", "store", "reason");

    private readonly Counter _frameOutcomes = Metrics.CreateCounter(
        "frame_outcomes_total", "Kết quả lấy frame cho sự kiện, theo provider.", "provider", "outcome");

    private readonly Counter _uploadOutcomes = Metrics.CreateCounter(
        "upload_outcomes_total", "Kết quả upload ảnh lên object storage.", "outcome");

    // (app_id, task) → các cặp (rule, group) đã phát. Dùng để gỡ ĐÚNG các chuỗi của events_emitted_total khi task bị gỡ
    private readonly ConcurrentDictionary<(string AppId, string TaskId), ConcurrentDictionary<(string Rule, string Group), byte>>
        _emittedSeries = new();

    public PrometheusSimulatorMetrics()
    {
        foreach (var outcome in new[] { UploadOutcomeLabel.Success, UploadOutcomeLabel.Failed, UploadOutcomeLabel.Dropped })
            _uploadOutcomes.WithLabels(outcome);
    }

    public void EventEmitted(UnitKey key, int? emittedGroup)
    {
        var group = GroupName(emittedGroup);
        _eventsEmitted.WithLabels(key.AppId, key.TaskId, key.RuleName, group).Inc();
        _emittedSeries.GetOrAdd((key.AppId, key.TaskId), _ => new()).TryAdd((key.RuleName, group), 0);
    }

    public void TaskRemoved(string appId, string taskId)
    {
        if (!_emittedSeries.TryRemove((appId, taskId), out var series))
        {
            return;   // task chưa từng phát sự kiện: không có gì để dọn
        }

        foreach (var (rule, group) in series.Keys)
        {
            _eventsEmitted.RemoveLabelled(appId, taskId, rule, group);
        }
    }

    public void GenerationOutcome(UnitKey key, RuleOutcome outcome) =>
        _generationOutcomes.WithLabels(key.AppId, key.RuleName, OutcomeName(outcome)).Inc();

    public void TickSkipped(UnitKey key, string reason) =>
        _ticksSkipped.WithLabels(key.AppId, key.RuleName, reason).Inc();

    public void CommandHandled(string appId, string command) =>
        _commandsHandled.WithLabels(appId, command).Inc();

    public void CommandRejected(string appId, string reason) =>
        _commandsRejected.WithLabels(appId, reason).Inc();

    public void RuleSkipped(string appId, string ruleName) =>
        _rulesSkipped.WithLabels(appId, ruleName).Inc();

    public void PanicRecovered(string site) =>
        _panicsRecovered.WithLabels(site).Inc();

    public void PublishFailed(string appId, string kind) =>
        _publishFailures.WithLabels(appId, kind).Inc();

    public void BrokerReconnect(string appId, string result) =>
        _brokerReconnects.WithLabels(appId, result).Inc();

    public void CorrelationEvicted(string appId, string store, string reason) =>
        _correlationEvicted.WithLabels(appId, store, reason).Inc();

    public void FrameAcquired(string provider, string outcome) =>
        _frameOutcomes.WithLabels(provider, outcome).Inc();

    public void UploadOutcome(string outcome) =>
        _uploadOutcomes.WithLabels(outcome).Inc();

    // Nhãn nhóm giống GET /rules (EmittedGroup trong RuleDefinition)
    private static string GroupName(int? group) => group switch
    {
        1 => "density",
        2 => "violation",
        3 => "recognition",
        4 => "abnormal",
        _ => "none",
    };

    // Tên theo FR-GEN-8
    private static string OutcomeName(RuleOutcome outcome) => outcome switch
    {
        RuleOutcome.Emitted => "emitted",
        RuleOutcome.NoMessage => "no_message",
        RuleOutcome.Precondition => "precondition",
        _ => "error",
    };
}