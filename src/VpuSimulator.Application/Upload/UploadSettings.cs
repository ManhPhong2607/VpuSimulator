using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using VpuSimulator.Application.Identity;
using VpuSimulator.Application.Options;

namespace VpuSimulator.Application.Upload;

public enum UploadOnFull { Block, Drop }

public sealed record ObjectStoreSettings(string Endpoint, string Bucket, bool UseSsl, string AccessKey, string SecretKey)
{
    private static readonly Regex BucketName = new("^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$", RegexOptions.Compiled);

    public string ServiceUrl => $"{(UseSsl ? "https" : "http")}://{Endpoint}";

    public static bool TryResolve(
        ObjectStoreOptions options,
        [NotNullWhen(true)] out ObjectStoreSettings? settings,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(options);
        var found = new List<string>();

        var endpoint = options.Endpoint?.Trim() ?? "";
        if (endpoint.Length == 0)
        {
            found.Add("ObjectStore:Endpoint: không được để trống (dạng host:port).");
        }
        else
        {
            var hasScheme = endpoint.Contains("://") || endpoint.Contains('/');
            var validHost = Uri.TryCreate("http://" + endpoint, UriKind.Absolute, out var uri) && uri.Host.Length > 0;
            if (hasScheme || !validHost)
                found.Add($"ObjectStore:Endpoint = '{endpoint}': chỉ ghi host:port, không kèm http://, https:// hay đường dẫn (SSL đặt ở ObjectStore:UseSsl).");
        }

        var bucket = options.Bucket?.Trim() ?? "";
        if (!BucketName.IsMatch(bucket))
            found.Add($"ObjectStore:Bucket = '{bucket}': không hợp lệ theo quy tắc đặt tên bucket của S3 (3–63 ký tự: chữ thường, số, '-', '.').");

        if (string.IsNullOrWhiteSpace(options.AccessKey)) found.Add("ObjectStore:AccessKey: không được để trống.");
        if (string.IsNullOrWhiteSpace(options.SecretKey)) found.Add("ObjectStore:SecretKey: không được để trống.");

        errors = found;
        if (found.Count > 0)
        {
            settings = null;
            return false;
        }

        settings = new ObjectStoreSettings(endpoint, bucket, options.UseSsl, options.AccessKey, options.SecretKey);
        return true;
    }
}

public sealed record UploadSettings(
    int Workers,
    int QueueSize,
    UploadOnFull OnFull,
    int MaxAttempts,
    TimeSpan DelayMin,
    TimeSpan DelayMax,
    bool Durable = false,
    string? StatePath = null)
{
    public static bool TryResolve(
        UploadOptions options,
        [NotNullWhen(true)] out UploadSettings? settings,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(options);
        var found = new List<string>();

        if (options.Workers <= 0) found.Add($"Upload:Workers = {options.Workers}: phải > 0.");
        if (options.QueueSize <= 0) found.Add($"Upload:QueueSize = {options.QueueSize}: phải > 0.");
        if (options.MaxAttempts <= 0) found.Add($"Upload:MaxAttempts = {options.MaxAttempts}: phải > 0.");

        var onFull = UploadOnFull.Block;
        switch ((options.OnFull ?? "").Trim().ToLowerInvariant())
        {
            case "block": onFull = UploadOnFull.Block; break;
            case "drop": onFull = UploadOnFull.Drop; break;
            default:
                found.Add($"Upload:OnFull = '{options.OnFull}': không hợp lệ, chấp nhận block hoặc drop.");
                break;
        }

        var min = Duration(options.DelayMin, "Upload:DelayMin");
        var max = Duration(options.DelayMax, "Upload:DelayMax");
        if (min > max)
            found.Add($"Upload:DelayMin = '{options.DelayMin}' lớn hơn Upload:DelayMax = '{options.DelayMax}': phải DelayMin ≤ DelayMax.");

        string? statePath = null;
        if (options.Durable)
        {
            if (string.IsNullOrWhiteSpace(options.StatePath))
            {
                found.Add("Upload:StatePath: bắt buộc khi Upload:Durable = true (thư mục lưu trạng thái hàng đợi).");
            }
            else
            {
                try
                {
                    statePath = Path.GetFullPath(options.StatePath.Trim());
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
                {
                    found.Add($"Upload:StatePath = '{options.StatePath}': không phải đường dẫn hợp lệ.");
                }
            }
        }

        errors = found;
        if (found.Count > 0)
        {
            settings = null;
            return false;
        }

        settings = new UploadSettings(options.Workers, options.QueueSize, onFull, options.MaxAttempts, min, max,
            options.Durable, statePath);
        return true;

        TimeSpan Duration(string? text, string key)
        {
            if (!DurationParser.TryParse(text, out var value))
            {
                found.Add($"{key} = '{text}': thời lượng không hợp lệ, ví dụ 500ms, 10s, 1m.");
                return TimeSpan.Zero;
            }

            if (value < TimeSpan.Zero) found.Add($"{key} = '{text}': phải ≥ 0.");
            return value;
        }
    }
}

