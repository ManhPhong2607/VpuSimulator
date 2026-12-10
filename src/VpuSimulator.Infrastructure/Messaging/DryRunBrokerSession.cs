using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VpuSimulator.Application.Interfaces.Messaging;
using VpuSimulator.Application.Interfaces.Metrics;
using VpuSimulator.Application.Logging;
using VpuSimulator.Application.Messaging;

namespace VpuSimulator.Infrastructure.Messaging;

/// <summary>
/// NFR-USE-5: session "chạy khô" — KHÔNG mở kết nối nào. Publish chỉ serialize rồi ghi log "message sent"
/// (giống session thật, FR-OBS-3). Không lưu bản tin ở đâu, nên không có vùng nhớ nào phình ra (NFR-PERF-7):
/// nơi duy nhất còn lại là bộ đệm log vốn đã có giới hạn.
/// Bắt chước đúng vòng đời của RabbitMqBrokerSession để heartbeat không phải biết đang dry-run:
/// StartAsync trả về ngay; OnConnectedAsync chạy ở nền; trong callback publish được phép nhưng IsConnected còn false.
/// Không có chiều nhận: OnMessageAsync không bao giờ được gọi (lệnh đi qua Control API)
/// </summary>
public sealed class DryRunBrokerSession : IBrokerSession
{
    private readonly string _brokerName;
    private readonly string _appId;
    private readonly ILogger _logger;
    private readonly RuntimeLogSettings? _logSettings;
    private readonly ISimulatorMetrics _metrics;
    private readonly JsonSerializerOptions _json = new();   // cùng mặc định với session thật
    private readonly CancellationTokenSource _stop = new();

    private volatile bool _ready;       // được phép publish (kể cả bên trong OnConnectedAsync)
    private volatile bool _connected;   // chỉ true sau khi OnConnectedAsync chạy xong
    private int _started;
    private int _disposed;

    public DryRunBrokerSession(
        string brokerName,
        string appId,
        ILogger? logger = null,
        RuntimeLogSettings? logSettings = null,
        ISimulatorMetrics? metrics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brokerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        _brokerName = brokerName;
        _appId = appId;
        _logger = logger ?? NullLogger.Instance;
        _logSettings = logSettings;
        _metrics = metrics ?? NullSimulatorMetrics.Instance;
    }

    public bool IsConnected => _connected;

    public Func<CancellationToken, Task>? OnConnectedAsync { get; set; }

    public Func<InboundMessage, CancellationToken, Task>? OnMessageAsync { get; set; }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (Interlocked.Exchange(ref _started, 1) == 1)
            throw new InvalidOperationException("Session đã được Start.");

        // Task.Run: callback chạy ngoài luồng gọi, giống session thật (StartAsync không chờ "kết nối").
        // Dùng token riêng của session, không dùng cancellationToken của caller (có thể là token của một request HTTP đã kết thúc).
        _ = Task.Run(() => ConnectAsync(_stop.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task ConnectAsync(CancellationToken ct)
    {
        _ready = true;
        _logger.LogInformation(
            "Identity {AppId} chạy dry-run trên target '{Broker}': không kết nối broker, bản tin chỉ được ghi log",
            _appId, _brokerName);
        try
        {
            if (OnConnectedAsync is { } callback)
                await callback(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Identity {AppId}: callback OnConnected bị lỗi (dry-run)", _appId);   // nuốt lỗi, giống session thật
        }
        _connected = true;
    }

    public Task PublishAsync(string routingKey, object envelope, CancellationToken cancellationToken = default)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(routingKey);
            ArgumentNullException.ThrowIfNull(envelope);

            var body = JsonSerializer.SerializeToUtf8Bytes(envelope, envelope.GetType(), _json);
            if (!_ready)
                throw new InvalidOperationException(
                    $"Identity '{_appId}' chưa kết nối tới broker '{_brokerName}' (dry-run).");

            LogSent(routingKey, body);
            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _metrics.PublishFailed(_appId, RoutingKeys.KindOf(routingKey ?? string.Empty));
            return Task.FromException(ex);
        }
    }

    // FR-OBS-3: giống session thật. Bình thường ở debug; verbose thì ở info kèm payload (cắt theo max_body_log).
    private void LogSent(string routingKey, byte[] body)
    {
        var verbose = _logSettings?.Verbose == true;
        var level = verbose ? LogLevel.Information : LogLevel.Debug;
        if (!_logger.IsEnabled(level)) return;

        var info = MessageSentLog.Describe(routingKey, body, verbose, _logSettings?.MaxBodyLog ?? 4096);
        if (verbose)
            _logger.LogInformation(
                "message sent app={AppId} {RoutingKey} kind={Kind} size={SizeBytes} truncated={Truncated} payload={Payload}",
                _appId, routingKey, info.Kind, info.SizeBytes, info.Truncated, info.Payload);
        else
            _logger.LogDebug("message sent app={AppId} {RoutingKey} kind={Kind} size={SizeBytes}",
                _appId, routingKey, info.Kind, info.SizeBytes);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return ValueTask.CompletedTask;
        _ready = false;
        _connected = false;
        _stop.Cancel();
        return ValueTask.CompletedTask;
    }
}

