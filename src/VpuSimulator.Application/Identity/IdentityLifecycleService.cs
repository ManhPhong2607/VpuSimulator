using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Interfaces.Messaging;
using VpuSimulator.Application.Messaging;
using VpuSimulator.Application.Options;
using VpuSimulator.Application.State;
using VpuSimulator.Application.Scheduling;
using VpuSimulator.Domain.FollowUp;
using VpuSimulator.Application.Events;

namespace VpuSimulator.Application.Identity;

/// <summary>Kết quả thêm identity — Control API ánh xạ: Duplicate → 409, Invalid/UnknownBroker/Unknown Profile → 400</summary>
public enum IdentityOpResult
{
    Added,
    Duplicate,
    InvalidAppId,
    InvalidHeartbeat,
    UnknownBroker,
    Failed,
    UnknownProfile,
    LimitReached,
    HeartbeatBelowMinimum,
    ShuttingDown,
}

public enum HeartbeatUpdateResult
{
    Updated,
    NotFound,
    Invalid,
    BelowMinimum,
}

public sealed record IdentityStatus(
    string AppId,
    bool IsConnected,
    long HeartbeatFailures,
    DateTimeOffset? LastHeartbeatAt,
    TimeSpan HeartbeatInterval,
    bool Enabled,
    bool HeartbeatEnabled);

/// <summary>
/// Quản lý vòng đời các identity: thêm lúc khởi động hoặc runtime, gỡ, tắt có trật tự
/// Mỗi identity có session broker riêng + vòng heartbeat riêng, chạy độc lập
///
/// Class thường, KHÔNG phải BackgroundService, để Application không phụ thuộc gói Hosting. Lớp host (Api) bọc nó trong
/// IHostedService: StartAsync → AddAsync từng identity trong cấu hình; StopAsync → StopAllAsync 
/// </summary>
public sealed class IdentityLifecycleService : IAsyncDisposable
{
    private static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(30); // cấu hình: "≤ 0 nghĩa là 30s"
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5); // giới hạn thời gian gửi status stop

    private readonly IMessageBrokerFactory _factory;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, RunningIdentity> _identities = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1); // thêm/gỡ identity hiếm, tuần tự hoá cho đơn giản
    private readonly Func<TimeSpan, TimeSpan>? _heartbeatJitter;
    private readonly IInboundMessageHandler? _inboundHandler;
    private readonly ITaskStore? _taskStore;
    private readonly IUnitRegistry? _units;
    private readonly Func<string, SimulationProfile?>? _profileResolver;
    private readonly ICorrelationStore? _correlationStore;
    private readonly SseEventBus? _sse;
    private readonly LimitsSettings _limits;
    private readonly Func<string, Action<SimulationProfile>, bool>? _profileBinder;
    // Đặt true khi bắt đầu tắt máy. volatile: đọc được không cần khoá; AddAsync kiểm lại SAU khi giữ _gate
    private volatile bool _closed;

    public IdentityLifecycleService(
        IMessageBrokerFactory factory,
        TimeProvider time,
        ILoggerFactory? loggerFactory = null,
        Func<TimeSpan, TimeSpan>? heartbeatJitter = null,
        IInboundMessageHandler? inboundHandler = null,
        ITaskStore? taskStore = null,
        IUnitRegistry? units = null,
        Func<string, SimulationProfile?>? profileResolver = null,
        ICorrelationStore? correlationStore = null,
        SseEventBus? sse = null,
        LimitsSettings? limits = null,
        Func<string, Action<SimulationProfile>, bool>? profileBinder = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(time);
        _factory = factory;
        _time = time;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<IdentityLifecycleService>();
        _heartbeatJitter = heartbeatJitter;
        _inboundHandler = inboundHandler;
        _taskStore = taskStore;
        _units = units;
        _profileResolver = profileResolver;
        _correlationStore = correlationStore;
        _sse = sse;
        _limits = limits ?? LimitsSettings.Unlimited;
        _profileBinder = profileBinder;
    }

    //Danh sách app_id đang chạy
    public IReadOnlyCollection<string> AppIds => _identities.Keys.ToArray();
    public TimeSpan MinHeartbeat => _limits.MinHeartbeat;
    public int MaxIdentities => _limits.MaxIdentities;

    public async Task<IdentityOpResult> AddAsync(IdentityOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var appId = options.AppId;
        if (!AppIdRules.IsValid(appId))
        {
            return IdentityOpResult.InvalidAppId;
        }

        var check = ResolveInterval(options.Heartbeat, out var interval);
        if (check == IntervalCheck.Unparseable)
        {
            return IdentityOpResult.InvalidHeartbeat;
        }
        if (check == IntervalCheck.BelowMinimum)
        {
            return IdentityOpResult.HeartbeatBelowMinimum;
        }

        var brokerName = string.IsNullOrWhiteSpace(options.Broker) ? BrokerTargetOptions.DefaultName : options.Broker;
        if (!_factory.Exists(brokerName))
        {
            return IdentityOpResult.UnknownBroker;
        }

        SimulationProfile? profile = null;
        if (!string.IsNullOrWhiteSpace(options.Profile))
        {
            profile = _profileResolver?.Invoke(options.Profile);
            if (profile is null)
            {
                return IdentityOpResult.UnknownProfile;
            }
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Đang tắt máy thì không thêm identity mới. Kiểm SAU khi giữ _gate: StopAllAsync cũng lấy _gate một lần
            // sau khi đặt cờ, nên AddAsync nào đã qua đây thì StopAllAsync sẽ chờ nó xong rồi mới chụp danh sách.
            if (_closed)
            {
                return IdentityOpResult.ShuttingDown;
            }

            if (_identities.ContainsKey(appId))
            {
                return IdentityOpResult.Duplicate;
            }

            //kiểm đếm trong cổng _gate nên hai request cùng lúc không cùng lọt qua trần.
            // Đặt SAU kiểm trùng để app_id trùng vẫn báo Duplicate chứ không báo "đã đủ".
            if (_identities.Count >= _limits.MaxIdentities)
            {
                _logger.LogWarning("Từ chối identity {AppId}: đã đủ Limits:MaxIdentities = {Max}", appId, _limits.MaxIdentities);
                return IdentityOpResult.LimitReached;
            }

            IBrokerSession session;
            try
            {
                session = _factory.CreateSession(brokerName, appId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Cannot create broker session for identity {AppId} on target {Broker}", appId,
                    brokerName);
                return IdentityOpResult.Failed;
            }

            if (profile is not null)
            {
                // Profile đã tra ở đầu hàm có thể đã bị xoá hoặc sửa từ lúc đó. Gán lại bằng cách tra LẠI và gán
                // trong cùng khoá với Delete/Update profile (profileBinder); không có binder thì dùng bản đã tra.
                bool bound;
                if (_profileBinder is null)
                {
                    _units?.SetIdentityProfile(appId, profile);
                    bound = true;
                }
                else
                {
                    bound = _profileBinder(options.Profile!, p => _units?.SetIdentityProfile(appId, p));
                }

                if (!bound)
                {
                    // Profile vừa bị xoá: session mới tạo chưa Start nên chỉ cần đóng, chưa có gì để dọn thêm
                    await DisposeSessionAsync(session, appId).ConfigureAwait(false);
                    return IdentityOpResult.UnknownProfile;
                }
            }

            var registered = false;
            CancellationTokenSource? cts = null;
            try
            {
                cts = new CancellationTokenSource();
                var power = new IdentityPower();
                var gated = new GatedMessageBroker(session, () => power.VpuEnabled);
                var loop = new HeartbeatLoop
                (session,
                    appId,
                    interval,
                    _time, _loggerFactory.CreateLogger<HeartbeatLoop>(),
                    _heartbeatJitter?.Invoke(interval) ?? TimeSpan.Zero);
                // Mỗi lần (re)subscribe → phát status running cấp process
                session.OnConnectedAsync = async token =>
                {
                    // VPU Off: không phát gì, kể cả sau khi nối lại (contract 10.2-1)
                    if (!power.VpuEnabled)
                    {
                        return;
                    }

                    // Thứ tự bắt buộc: running trước, rồi heartbeat ngay, để VMS không phải chờ thêm một chu kỳ sau khi nối lại.
                    await PublishProcessStatusAsync(session, appId, StatusMessages.ProcessRunning, token)
                        .ConfigureAwait(false);
                    if (!power.HeartbeatEnabled)
                    {
                        return;
                    }

                    await session.PublishAsync(RoutingKeys.Status(appId),
                        StatusMessages.Heartbeat(appId, _time.GetUtcNow()), token).ConfigureAwait(false);
                    loop.RecordHeartbeatSuccess();
                };
                // Mọi lệnh VMS gửi xuống identity này đi vào một handler chung, kèm appId để handler biết thuộc identity nào.
                // Handler nhận broker đã qua cổng: khi VPU Off thì status phản hồi bị bỏ nhưng task vẫn được lưu.
                // Phải đặt TRƯỚC StartAsync, để không mất bản tin nào ngay sau khi subscribe.
                if (_inboundHandler is not null)
                {
                    session.OnMessageAsync = (message, token) =>
                        _inboundHandler.HandleAsync(appId, gated, message, token);
                }

                await session.StartAsync(cancellationToken).ConfigureAwait(false);

                var loopTask = loop.RunAsync(cts.Token); // chạy tới await đầu tiên rồi trả Task về

                _identities[appId] = new RunningIdentity(session, gated, power, cts, loop, loopTask);
                registered = true;
                _sse?.Publish("identity_added", new {type = "identity_added", app_id = appId});
                return IdentityOpResult.Added;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Cannot start identity {AppId}", appId);
                return IdentityOpResult.Failed;
            }
            finally
            {
                if (!registered)
                {
                    cts?.Cancel(); // dừng vòng heartbeat nếu đã lỡ chạy
                    cts?.Dispose();
                    await DisposeSessionAsync(session, appId).ConfigureAwait(false);
                    _units?.ForgetIdentity(appId);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Gỡ identity: dừng heartbeat → phát status stop (nếu đang kết nối) → ĐÓNG session broker.
    /// False nếu không có identity này
    /// </summary>
    public async Task<bool> RemoveAsync(string appId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(appId);

        if (!_identities.TryGetValue(appId, out var running)) return false;
        if (Interlocked.Exchange(ref running.Stopping, 1) == 1) return false;

        // Ngừng nhận lệnh VMS NGAY. Dừng identity mất tới vài giây (chờ heartbeat, phát stop, đóng session); nếu consumer
        // còn mở trong lúc đó thì add-task đến sẽ tạo task và unit mới cho identity sắp biến mất, và chúng mồ côi vĩnh viễn.
        running.Session.OnMessageAsync = null;

        // Gỡ task/unit sớm để unit ngừng phát ngay trong lúc dừng identity
        ClearTasksAndUnits(appId);

        try
        {
            await StopIdentityAsync(appId, running, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Lệnh đang xử lý dở đúng lúc ngắt callback có thể vừa kịp tạo task: dọn thêm một lần sau khi session đã đóng
            // (Clear và ForgetIdentity đều idempotent).
            ClearTasksAndUnits(appId);

            // Xoá correlation SAU khi dừng: heartbeat đã ngừng, session đã đóng, runner đã bị gỡ ở các bước trên,
            // nên không còn ai ghi thêm entry của identity này (FR-ID-6).
            try
            {
                _correlationStore?.Clear(appId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Identity {AppId}: lỗi khi xoá correlation", appId);
            }

            _identities.TryRemove(new KeyValuePair<string, RunningIdentity>(appId, running));
        }

        _sse?.Publish("identity_removed", new { type = "identity_removed", app_id = appId });
        return true;
    }

    // Không ném exception: lỗi dọn dẹp không được làm dừng việc gỡ identity
    private void ClearTasksAndUnits(string appId)
    {
        try
        {
            ClearTasks(appId);
            _units?.ForgetIdentity(appId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Identity {AppId}: lỗi khi gỡ task/unit, vẫn tiếp tục dừng identity", appId);
        }
    }

    // Tắt có trật tự: mỗi identity phát stop cấp process rồi đóng session
    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        // Đặt cờ TRƯỚC để AddAsync mới vào bị từ chối, rồi lấy _gate một lần để chờ AddAsync đang chạy dở xong.
        // Sau đó mới chụp danh sách: không còn identity nào được thêm sau lúc chụp.
        _closed = true;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            _gate.Release();
        }
        catch (OperationCanceledException)
        {
            // Hết thời gian chờ: vẫn dừng những identity đã có, cờ _closed đã chặn identity mới
            _logger.LogWarning("Hết thời gian chờ lệnh thêm identity đang chạy dở khi tắt máy");
        }

        var appIds = _identities.Keys.ToArray();
        await Task.WhenAll(appIds.Select(id => RemoveAsync(id, cancellationToken))).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAllAsync().ConfigureAwait(false);

        // Cố ý KHÔNG Dispose _gate: AddAsync đến muộn vẫn gọi WaitAsync/Release được và nhận ShuttingDown,
        // thay vì ném ObjectDisposedException. SemaphoreSlim chỉ cấp phát WaitHandle khi có người dùng
        // AvailableWaitHandle, nên không có tài nguyên nào bị bỏ sót.
    }

    private async Task StopIdentityAsync(string appId, RunningIdentity running, CancellationToken cancellationToken)
    {
        // 1) Dừng heartbeat trước, để heartbeat không chen vào sau status stop.
        running.Cts.Cancel();
        try
        {
            await running.LoopTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Heartbeat loop of identity {AppId} ended with error", appId);
        }

        // 2) Phát stop (best-effort, có giới hạn thời gian). Mất kết nối thì không gửi được không đệm.
        if (running.Session.IsConnected)
        {
            using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopCts.CancelAfter(StopTimeout);
            try
            {
                await PublishProcessStatusAsync(running.Session, appId, StatusMessages.ProcessStop, stopCts.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Cannot publish stop status for identity {AppId}", appId);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Publishing stop status for identity {AppId} was cancelled or timed out", appId);
            }
        }

        // 3) Đóng session: ngừng nhận lệnh, giải phóng tài nguyên.
        await DisposeSessionAsync(running.Session, appId).ConfigureAwait(false);
        running.Cts.Dispose();
    }

    private async Task PublishProcessStatusAsync(
        IBrokerSession session,
        string appId,
        Func<string, DateTimeOffset, StatusMessage> build,
        CancellationToken cancellationToken)
    {
        var message = build(appId, _time.GetUtcNow());
        await session.PublishAsync(RoutingKeys.Status(appId), message, cancellationToken).ConfigureAwait(false);
    }

    private void ClearTasks(string appId)
    {
        if (_taskStore is null) return;
        var removed = _taskStore.Clear(appId);
        if (removed.Count > 0)
        {
            _logger.LogInformation("Identity {AppId}: đã xóa {Count} task", appId, removed.Count);
        }
    }

    private async Task DisposeSessionAsync(IBrokerSession session, string appId)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while closing broker session of identity {AppId}", appId);
        }
    }

    private enum IntervalCheck { Ok, Unparseable, BelowMinimum }

    // Không còn static vì cần đọc sàn Limits:MinHeartbeat
    private IntervalCheck ResolveInterval(string? text, out TimeSpan interval)
    {
        interval = DefaultHeartbeat;
        if (string.IsNullOrWhiteSpace(text))
        {
            return IntervalCheck.Ok; // không cấu hình → mặc định 30s
        }

        if (!DurationParser.TryParse(text, out var parsed))
        {
            return IntervalCheck.Unparseable; // không parse được → từ chối ("heartbeat parse được")
        }

        // Chỉ giá trị DƯƠNG nhỏ hơn sàn bị từ chối; ≤ 0 vẫn nghĩa là 30s như quy tắc cấu hình cũ
        if (parsed > TimeSpan.Zero && parsed < _limits.MinHeartbeat)
        {
            return IntervalCheck.BelowMinimum;
        }

        interval = parsed > TimeSpan.Zero ? parsed : DefaultHeartbeat;
        return IntervalCheck.Ok;
    }

    private sealed class IdentityPower
    {
        // Khoá chung cho hai cờ và mọi hệ quả của chúng (Loop.Enabled, unit On/Off)
        public readonly object Sync = new();
        public volatile bool VpuEnabled = true;
        public volatile bool HeartbeatEnabled = true;
    }

    private sealed class RunningIdentity(
        IBrokerSession session,
        IMessageBroker gated,
        IdentityPower power,
        CancellationTokenSource cts,
        HeartbeatLoop loop,
        Task loopTask)
    {
        public IBrokerSession Session { get; } = session;
        public IMessageBroker Gated { get; } = gated;
        public IdentityPower Power { get; } = power;
        public CancellationTokenSource Cts { get; } = cts;
        public HeartbeatLoop Loop { get; } = loop;
        public Task LoopTask { get; } = loopTask;
        public int Stopping;
    }

    /// <summary>
    /// Đổi chu kỳ heartbeat của identity đang chạy. Cùng quy tắc lúc tạo: parse được, ≤ 0 nghĩa là 30s.
    /// Khác lúc tạo: chuỗi rỗng bị từ chối (PATCH phải nói rõ muốn gì).
    /// </summary>
    public HeartbeatUpdateResult SetHeartbeatInterval(string appId, string? text)
    {
        ArgumentNullException.ThrowIfNull(appId);

        if (!_identities.TryGetValue(appId, out var running))
        {
            return HeartbeatUpdateResult.NotFound;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return HeartbeatUpdateResult.Invalid;
        }

        var check = ResolveInterval(text, out var interval);
        if (check == IntervalCheck.Unparseable)
        {
            return HeartbeatUpdateResult.Invalid;
        }
        if (check == IntervalCheck.BelowMinimum)
        {
            return HeartbeatUpdateResult.BelowMinimum;
        }

        running.Loop.SetInterval(interval);
        _logger.LogInformation("Identity {AppId}: đổi chu kỳ heartbeat thành {Interval}", appId, interval);
        return HeartbeatUpdateResult.Updated;
    }
    
    /// <summary>VPU On/Off. Off: ngừng heartbeat và mọi bản tin ra, mọi unit ngừng phát; session vẫn chạy, lệnh VMS vẫn được lưu. False nếu không có identity.</summary>
    public bool SetEnabled(string appId, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(appId);

        if (!_identities.TryGetValue(appId, out var running))
        {
            return false;
        }

        // Ghi cờ và hệ quả trong một khoá, nếu không hai lệnh đồng thời có thể để VPU Off mà heartbeat vẫn chạy
        lock (running.Power.Sync)
        {
            running.Power.VpuEnabled = enabled;                              // cổng trước
            running.Loop.Enabled = enabled && running.Power.HeartbeatEnabled;
            _units?.SetIdentityOff(appId, !enabled);                         // rồi unit
        }

        _logger.LogInformation("Identity {AppId}: VPU {State}", appId, enabled ? "On" : "Off");
        return true;
    }

    /// <summary>Bật/tắt riêng heartbeat. Tắt thì VMS coi VPU offline (contract 10.2-2). False nếu không có identity.</summary>
    public bool SetHeartbeatEnabled(string appId, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(appId);

        if (!_identities.TryGetValue(appId, out var running))
        {
            return false;
        }

        lock (running.Power.Sync)
        {
            running.Power.HeartbeatEnabled = enabled;
            running.Loop.Enabled = enabled && running.Power.VpuEnabled;
        }

        _logger.LogInformation("Identity {AppId}: heartbeat {State}", appId, enabled ? "bật" : "tắt");
        return true;
    }

    /// <summary>
    /// Vòng heartbeat của identity có đang bật không (= VPU On và heartbeat On); null nếu không có identity.
    /// Dùng để chẩn đoán và để test điều kiện tranh chấp, vì IdentityStatus không có trường này.
    /// </summary>
    public bool? IsHeartbeatLoopEnabled(string appId) =>
        _identities.TryGetValue(appId, out var running) ? running.Loop.Enabled : null;

    public IReadOnlyList<IdentityStatus> GetStatuses() =>
        _identities.Select(kv => new IdentityStatus(kv.Key, kv.Value.Session.IsConnected,
                kv.Value.Loop.PublishFailureCount, kv.Value.Loop.LastHeartbeatAt, kv.Value.Loop.Interval,
                kv.Value.Power.VpuEnabled, kv.Value.Power.HeartbeatEnabled))
            .OrderBy(s => s.AppId, StringComparer.Ordinal).ToList();

    public IMessageBroker? TryGetBroker(string appId) =>
        _identities.TryGetValue(appId, out var running) ? running.Gated : null;
}