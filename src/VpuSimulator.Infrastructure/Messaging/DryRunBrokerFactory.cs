using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VpuSimulator.Application.Interfaces.Messaging;
using VpuSimulator.Application.Interfaces.Metrics;
using VpuSimulator.Application.Logging;

namespace VpuSimulator.Infrastructure.Messaging;

/// <summary>
/// NFR-USE-5: thay RabbitMqBrokerFactory khi chạy --dry-run. Vẫn nhớ tên các target trong cấu hình,
/// để identity trỏ vào target không tồn tại vẫn bị báo lỗi giống chế độ thật (không dùng thông tin kết nối)
/// </summary>
public sealed class DryRunBrokerFactory : IMessageBrokerFactory
{
    private readonly HashSet<string> _targets;
    private readonly ILoggerFactory _loggerFactory;
    private readonly RuntimeLogSettings? _logSettings;
    private readonly ISimulatorMetrics? _metrics;

    public DryRunBrokerFactory(
        IEnumerable<string> targetNames,
        ILoggerFactory? loggerFactory = null,
        RuntimeLogSettings? logSettings = null,
        ISimulatorMetrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(targetNames);
        _targets = new HashSet<string>(targetNames, StringComparer.OrdinalIgnoreCase);
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logSettings = logSettings;
        _metrics = metrics;
    }

    public bool Exists(string brokerName) => !string.IsNullOrWhiteSpace(brokerName) && _targets.Contains(brokerName);

    public IBrokerSession CreateSession(string brokerName, string appId)
    {
        if (!Exists(brokerName))
            throw new ArgumentException($"Broker target '{brokerName}' không có trong cấu hình.", nameof(brokerName));

        return new DryRunBrokerSession(
            brokerName, appId, _loggerFactory.CreateLogger<DryRunBrokerSession>(), _logSettings, _metrics);
    }
}

