using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Interfaces.Metrics;

namespace VpuSimulator.Application.Upload;

/// <summary>
/// Hàng đợi upload trong bộ nhớ (FR-OBJ-2..5). Độ trễ chủ ý KHÔNG chiếm worker: mỗi job tự chờ tới hạn rồi mới xin một ô gửi.
/// Có <paramref name="store"/> thì là chế độ durable (FR-OBJ-6): job được lưu xuống đĩa và Restore() nạp lại sau khi khởi động.
/// </summary>
public sealed class UploadQueue : IUploadQueue, IAsyncDisposable
{
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(5);

    private readonly IObjectStorage _storage;
    private readonly UploadSettings _settings;
    private readonly ISimulatorMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly Random _random;
    private readonly IUploadJobStore? _store;
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _senders;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Task, byte> _running = new();
    private int _disposed;
    private long _dropped;
    private long _persistFailures;

    public UploadQueue(IObjectStorage storage, UploadSettings settings, ISimulatorMetrics metrics, TimeProvider time,
        ILogger? logger = null, Random? random = null, IUploadJobStore? store = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger;
        _random = random ?? Random.Shared;
        _store = store;
        _slots = new SemaphoreSlim(settings.QueueSize, settings.QueueSize);
        _senders = new SemaphoreSlim(settings.Workers, settings.Workers);
    }

    public int Depth => _settings.QueueSize - _slots.CurrentCount;

    public async ValueTask<bool> EnqueueAsync(UploadJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (Volatile.Read(ref _disposed) != 0)
        {
            Discard(job);
            return false;
        }

        try
        {
            if (!_slots.Wait(0))
            {
                if (_settings.OnFull == UploadOnFull.Drop)
                {
                    OnDropped(job);
                    return false;
                }

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
                await _slots.WaitAsync(linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            Discard(job);
            return false;
        }

        // Hạn gửi tính NGAY LÚC NÀY (không phải khi task kịp chạy), để độ trễ chính xác và test ổn định.
        // Việc lưu trạng thái chạy ngoài đường phát (bên trong RunAsync) để emitter không bị fsync chặn.
        var due = _time.GetUtcNow() + NextDelay();
        Spawn(job, Guid.NewGuid().ToString("N"), due, failedAttempts: 0, persist: true);
        return true;
    }

    /// <summary>
    /// FR-OBJ-6: nạp lại job còn dở từ lần chạy trước. Gọi đúng một lần lúc khởi động, trước khi nhận job mới.
    /// Trả số job đã nạp. Không durable thì không làm gì.
    /// </summary>
    public int Restore()
    {
        if (_store is null) return 0;

        var restored = 0;
        foreach (var stored in _store.LoadAll())
        {
            var p = stored.Job;
            var job = new UploadJob(p.ObjectKey, p.FilePath, p.IsTemporary);

            if (!File.Exists(p.FilePath))
            {
                _logger?.LogWarning("Bỏ job upload {Key} đã lưu: file ảnh {Path} không còn tồn tại", p.ObjectKey, p.FilePath);
                _metrics.UploadOutcome(UploadOutcomeLabel.Failed);
                _store.Delete(stored.Id);
                continue;
            }

            if (!_slots.Wait(0))
            {
                _logger?.LogWarning("Hàng đợi upload đầy ({Size}) khi nạp lại, bỏ job {Key}", _settings.QueueSize, p.ObjectKey);
                _metrics.UploadOutcome(UploadOutcomeLabel.Dropped);
                Discard(job);
                _store.Delete(stored.Id);
                continue;
            }

            Spawn(job, stored.Id, p.DueAt, p.FailedAttempts, persist: false);
            restored++;
        }

        if (restored > 0)
            _logger?.LogInformation("Đã nạp lại {Count} job upload từ lần chạy trước", restored);
        return restored;
    }

    private void Spawn(UploadJob job, string id, DateTimeOffset due, int failedAttempts, bool persist)
    {
        var task = Task.Run(() => RunAsync(job, id, due, failedAttempts, persist));
        _running[task] = 0;
        _ = task.ContinueWith(t => _running.TryRemove(t, out _), TaskScheduler.Default);
    }

    private async Task RunAsync(UploadJob job, string id, DateTimeOffset due, int failedAttempts, bool persist)
    {
        var ct = _stop.Token;
        var keep = false;   // true: tắt tiến trình khi job còn dở ở chế độ durable, giữ file trạng thái và ảnh cho lần chạy sau
        try
        {
            if (persist) TrySave(id, job, due, failedAttempts);

            for (var attempt = failedAttempts + 1; ; attempt++)
            {
                var wait = due - _time.GetUtcNow();
                if (wait > TimeSpan.Zero) await Task.Delay(wait, _time, ct).ConfigureAwait(false);

                await _senders.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await UploadOnceAsync(job, ct).ConfigureAwait(false);
                    _metrics.UploadOutcome(UploadOutcomeLabel.Success);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    Fail(job, ex, attempt);
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt >= _settings.MaxAttempts)
                    {
                        Fail(job, ex, attempt);
                        return;
                    }

                    _logger?.LogWarning(ex, "Upload {Key} lỗi lần {Attempt}/{Max}, sẽ thử lại sau một độ trễ mới",
                        job.ObjectKey, attempt, _settings.MaxAttempts);
                    due = _time.GetUtcNow() + NextDelay();
                    TrySave(id, job, due, attempt);   // lưu hạn mới và số lần đã lỗi để lần khởi động sau không thử lại từ đầu
                }
                finally
                {
                    _senders.Release();
                }
            }
        }
        catch (OperationCanceledException)
        {
            keep = _store is not null;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Upload {Key}: lỗi không lường trước, bỏ job", job.ObjectKey);
        }
        finally
        {
            if (!keep)
            {
                if (job.IsTemporary) FrameFiles.DeleteQuietly(job.FilePath, _logger);
                _store?.Delete(id);
            }

            _slots.Release();
        }
    }

    private void TrySave(string id, UploadJob job, DateTimeOffset due, int failedAttempts)
    {
        if (_store is null) return;
        try
        {
            _store.Save(id, new PersistedUploadJob(
                FileUploadJobStore.CurrentVersion, job.ObjectKey, job.FilePath, job.IsTemporary, due, failedAttempts));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Lỗi đĩa không được làm dừng việc upload: job vẫn chạy trong bộ nhớ, chỉ mất tính bền (NFR-REL-2/3)
            var n = Interlocked.Increment(ref _persistFailures);
            if (n == 1 || n % 1000 == 0)
                _logger?.LogWarning(ex,
                    "Không lưu được trạng thái job upload (lần {Count}): job vẫn được gửi nhưng sẽ mất nếu khởi động lại", n);
        }
    }

    private async Task UploadOnceAsync(UploadJob job, CancellationToken ct)
    {
        await using var stream = new FileStream(job.FilePath, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        });
        await _storage.UploadAsync(job.ObjectKey, stream, ct).ConfigureAwait(false);
    }

    private TimeSpan NextDelay()
    {
        var span = _settings.DelayMax - _settings.DelayMin;
        return span > TimeSpan.Zero ? _settings.DelayMin + span * _random.NextDouble() : _settings.DelayMin;
    }

    private void Fail(UploadJob job, Exception ex, int attempt)
    {
        _metrics.UploadOutcome(UploadOutcomeLabel.Failed);
        _logger?.LogWarning(ex, "Upload {Key} thất bại sau {Attempt} lần, bỏ job", job.ObjectKey, attempt);
    }

    private void OnDropped(UploadJob job)
    {
        _metrics.UploadOutcome(UploadOutcomeLabel.Dropped);
        Discard(job);
        var n = Interlocked.Increment(ref _dropped);
        if (n == 1 || n % 1000 == 0)
            _logger?.LogWarning("Hàng đợi upload đầy ({Size}), đã bỏ {Count} job (Upload:OnFull = drop)", _settings.QueueSize, n);
    }

    private void Discard(UploadJob job)
    {
        if (job.IsTemporary) FrameFiles.DeleteQuietly(job.FilePath, _logger);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        var pending = Depth;
        if (pending > 0)
        {
            if (_store is not null)
                _logger?.LogInformation("Hàng đợi upload dừng, giữ lại {Count} job đã lưu bền để gửi sau khi khởi động lại", pending);
            else
                _logger?.LogWarning("Hàng đợi upload dừng, bỏ {Count} job chưa gửi (chưa bật chế độ durable)", pending);
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(Task.WhenAll(_running.Keys), Task.Delay(DisposeWait)).ConfigureAwait(false);
        // Không Dispose _stop/semaphore: task chạy quá DisposeWait vẫn đang dùng chúng.
    }
}

public sealed class NullUploadQueue : IUploadQueue
{
    public static readonly NullUploadQueue Instance = new();
    public int Depth => 0;

    public ValueTask<bool> EnqueueAsync(UploadJob job, CancellationToken cancellationToken = default)
    {
        if (job.IsTemporary) FrameFiles.DeleteQuietly(job.FilePath);
        return ValueTask.FromResult(false);
    }
}
