using System.Diagnostics;
using Prometheus;
using VpuSimulator.Application.Identity;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Interfaces.Metrics;
using VpuSimulator.Application.Scheduling;
using VpuSimulator.Application.State;

namespace VpuSimulator.Api.Hosting;

/// <summary>
/// Các gauge lấy từ trạng thái đang chạy. Giá trị được tính lại ngay trước mỗi lần Prometheus scrape,
/// nên luôn khớp với /status và không cần luồng nền riêng.
/// </summary>
public sealed class VpuMetrics
{
    private readonly IdentityLifecycleService _identities;
    private readonly IUnitRegistry _units;
    private readonly ITaskStore _tasks;
    private readonly EpsMeter _eps;
    private readonly ICorrelationStats _correlation;
    private readonly IUploadQueue? _uploads;

    private readonly Gauge _activeIdentities = Metrics.CreateGauge("active_identities", "Số identity đang chạy.");
    private readonly Gauge _activeTasks = Metrics.CreateGauge("active_tasks", "Số task đang chạy (mọi identity).");
    private readonly Gauge _activeUnits = Metrics.CreateGauge("active_units", "Số emission unit đang tồn tại.");
    private readonly Gauge _uploadQueueDepth = Metrics.CreateGauge("upload_queue_depth", "Độ sâu hàng đợi upload (job đang chờ độ trễ hoặc đang gửi).");
    private readonly Gauge _threads = Metrics.CreateGauge("threads", "Số luồng của tiến trình (để phát hiện rò rỉ luồng).");

    private readonly LabelledGauge _identityUp = new(Metrics.CreateGauge(
        "identity_up", "1 khi identity đang kết nối broker, 0 khi mất kết nối.", "app_id"));
    private readonly LabelledGauge _targetEps = new(Metrics.CreateGauge(
        "target_rate_eps", "eps mục tiêu của identity (chỉ có khi có unit đang ramp).", "app_id"));
    private readonly LabelledGauge _achievedEps = new(Metrics.CreateGauge(
        "achieved_rate_eps", "eps thực tế đạt được của identity.", "app_id"));
    private readonly LabelledGauge _correlationEntries = new(Metrics.CreateGauge(
        "correlation_entries", "Số mục correlation còn hiệu lực của identity.", "app_id", "store"), "correlation");

    private readonly object _refreshLock = new();

    public VpuMetrics(IdentityLifecycleService identities, IUnitRegistry units, ITaskStore tasks, EpsMeter eps,
        ICorrelationStats correlation, IUploadQueue? uploads = null)
    {
        _identities = identities;
        _units = units;
        _tasks = tasks;
        _eps = eps;
        _correlation = correlation;
        _uploads = uploads;

        // Prometheus gọi hàm này mỗi lần có người scrape /metrics
        Metrics.DefaultRegistry.AddBeforeCollectCallback(Refresh);
    }

    private void Refresh()
    {
        // Hai lần scrape cùng lúc không được chạy chồng nhau, vì LabelledGauge giữ danh sách nhãn đã xuất
        lock (_refreshLock)
        {
            var statuses = _identities.GetStatuses();
            var reading = _eps.Current;

            _activeIdentities.Set(statuses.Count);
            _activeUnits.Set(_units.Snapshots().Count);
            _uploadQueueDepth.Set(_uploads?.Depth ?? 0);
            _activeTasks.Set(statuses.Sum(s => _tasks.List(s.AppId).Count));

            using (var process = Process.GetCurrentProcess())
                _threads.Set(process.Threads.Count);

            _identityUp.Publish(statuses.ToDictionary(s => s.AppId, s => s.IsConnected ? 1.0 : 0.0, StringComparer.Ordinal));
            _achievedEps.Publish(reading.ByIdentity);
            _targetEps.Publish(reading.TargetByIdentity ?? new Dictionary<string, double>());

            // Mỗi identity đang chạy một dòng (0 nếu chưa có mục), dòng của identity đã gỡ biến mất
            var correlationCounts = _correlation.CountsByIdentity();
            _correlationEntries.Publish(statuses.ToDictionary(
                s => s.AppId,
                s => (double)correlationCounts.GetValueOrDefault(s.AppId),
                StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Gauge có nhãn app_id (và có thể thêm nhãn cố định, ví dụ store). Identity bị gỡ thì dòng của nó phải biến mất khỏi
    /// /metrics, nếu không sẽ báo mãi một identity không còn tồn tại.
    /// </summary>
    private sealed class LabelledGauge(Gauge gauge, params string[] fixedLabels)
    {
        private HashSet<string> _published = new(StringComparer.Ordinal);

        public void Publish(IReadOnlyDictionary<string, double> values)
        {
            foreach (var (appId, value) in values)
                gauge.WithLabels([appId, .. fixedLabels]).Set(value);

            foreach (var old in _published)
                if (!values.ContainsKey(old))
                    gauge.RemoveLabelled([old, .. fixedLabels]);

            _published = new HashSet<string>(values.Keys, StringComparer.Ordinal);
        }
    }
}