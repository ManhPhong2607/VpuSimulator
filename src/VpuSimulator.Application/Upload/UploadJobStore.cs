using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace VpuSimulator.Application.Upload;

/// <summary>Một job upload ở dạng lưu xuống đĩa (FR-OBJ-6). Chỉ chứa key, đường dẫn ảnh, hạn gửi, số lần đã lỗi: không có secret.</summary>
public sealed record PersistedUploadJob(
    int Version, string ObjectKey, string FilePath, bool IsTemporary, DateTimeOffset DueAt, int FailedAttempts);

public sealed record StoredUploadJob(string Id, PersistedUploadJob Job);

/// <summary>Nơi lưu bền các job đang chờ. Save/Delete phải nhanh, Delete không ném exception.</summary>
public interface IUploadJobStore
{
    void Save(string id, PersistedUploadJob job);

    void Delete(string id);

    IReadOnlyList<StoredUploadJob> LoadAll();
}

/// <summary>
/// Mỗi job một file `id.job.json` trong thư mục Upload:StatePath. Ghi theo kiểu "ghi file tạm, flush xuống đĩa, đổi tên" (NFR-REL-5):
/// nếu tiến trình chết giữa chừng thì file chính vẫn là bản trước đó nguyên vẹn.
/// </summary>
public sealed class FileUploadJobStore : IUploadJobStore
{
    public const int CurrentVersion = 1;
    private const string JobExt = ".job.json";
    private const string TempExt = ".tmp";
    private const string CorruptExt = ".corrupt";
    private static readonly JsonSerializerOptions Json = new();

    private readonly string _dir;
    private readonly ILogger? _logger;

    public FileUploadJobStore(string directory, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _dir = directory;
        _logger = logger;

        // Thư mục không dùng được thì khởi động phải thất bại ngay (thông báo rõ), không để lộ ra lúc đang chạy
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".probe-{Guid.NewGuid():N}{TempExt}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Upload:StatePath '{directory}' không dùng được ({ex.GetType().Name}). Kiểm tra thư mục tạo được và có quyền ghi.", ex);
        }
    }

    public void Save(string id, PersistedUploadJob job)
    {
        var final = PathOf(id);
        var temp = final + TempExt;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(job, Json);

        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, final, overwrite: true);
    }

    public void Delete(string id)
    {
        var final = PathOf(id);
        TryDelete(final);
        TryDelete(final + TempExt);
    }

    public IReadOnlyList<StoredUploadJob> LoadAll()
    {
        // File .tmp là phần sót của lần ghi bị ngắt giữa chừng; file chính (nếu có) vẫn là bản trước đó nguyên vẹn
        foreach (var leftover in Directory.EnumerateFiles(_dir, "*" + TempExt))
            TryDelete(leftover);

        var result = new List<StoredUploadJob>();
        foreach (var path in Directory.EnumerateFiles(_dir, "*" + JobExt).OrderBy(p => p, StringComparer.Ordinal))
        {
            var id = Path.GetFileName(path)[..^JobExt.Length];
            try
            {
                var job = JsonSerializer.Deserialize<PersistedUploadJob>(File.ReadAllBytes(path), Json);
                if (job is null || job.Version != CurrentVersion
                    || string.IsNullOrWhiteSpace(job.ObjectKey) || string.IsNullOrWhiteSpace(job.FilePath))
                    throw new JsonException("job không hợp lệ hoặc khác phiên bản");

                result.Add(new StoredUploadJob(id, job));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Không để một file hỏng làm sập khởi động (NFR-REL-4): giữ lại làm bằng chứng
                _logger?.LogWarning(ex, "File trạng thái upload {Path} hỏng, đổi tên thành {Ext} và bỏ qua", path, CorruptExt);
                try { File.Move(path, path + CorruptExt, overwrite: true); }
                catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                {
                    _logger?.LogWarning(moveEx, "Không đổi tên được file trạng thái hỏng {Path}", path);
                }
            }
        }

        return result;
    }

    private string PathOf(string id) => Path.Combine(_dir, id + JobExt);

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Không xoá được file trạng thái upload {Path}", path);
        }
    }
}
