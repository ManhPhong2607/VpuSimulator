using System.Diagnostics.CodeAnalysis;
using VpuSimulator.Application.Identity;

namespace VpuSimulator.Application.Options;

public sealed record LimitsSettings(
    long MaxRequestBodyBytes,
    int MaxIdentities,
    int MaxTasksPerIdentity,
    int MaxRulesPerTask,
    int MaxProfiles,
    TimeSpan MinHeartbeat,
    TimeSpan MinProfileInterval)
{
    /// <summary>Không giới hạn gì. Dùng khi bên dựng không truyền Limits (chủ yếu là test cũ).</summary>
    public static LimitsSettings Unlimited { get; } =
        new(long.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, TimeSpan.Zero, TimeSpan.Zero);

    public static bool TryResolve(
        LimitsOptions options,
        [NotNullWhen(true)] out LimitsSettings? settings,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(options);
        var found = new List<string>();

        if (options.MaxRequestBodyBytes <= 0) found.Add($"Limits:MaxRequestBodyBytes = {options.MaxRequestBodyBytes}: phải > 0.");
        if (options.MaxIdentities <= 0) found.Add($"Limits:MaxIdentities = {options.MaxIdentities}: phải > 0.");
        if (options.MaxTasksPerIdentity <= 0) found.Add($"Limits:MaxTasksPerIdentity = {options.MaxTasksPerIdentity}: phải > 0.");
        if (options.MaxRulesPerTask <= 0) found.Add($"Limits:MaxRulesPerTask = {options.MaxRulesPerTask}: phải > 0.");
        if (options.MaxProfiles <= 0) found.Add($"Limits:MaxProfiles = {options.MaxProfiles}: phải > 0.");
        var minHeartbeat = Duration(options.MinHeartbeat, "Limits:MinHeartbeat", found);
        var minInterval = Duration(options.MinProfileInterval, "Limits:MinProfileInterval", found);

        errors = found;
        if (found.Count > 0)
        {
            settings = null;
            return false;
        }

        settings = new LimitsSettings(
            options.MaxRequestBodyBytes, options.MaxIdentities, options.MaxTasksPerIdentity,
            options.MaxRulesPerTask, options.MaxProfiles, minHeartbeat, minInterval);
        return true;
    }

    private static TimeSpan Duration(string? text, string key, List<string> found)
    {
        if (!DurationParser.TryParse(text, out var value) || value <= TimeSpan.Zero)
        {
            found.Add($"{key} = '{text}': không hợp lệ, cần thời lượng > 0 như 500ms, 30s.");
            return TimeSpan.Zero;
        }
        return value;
    }
}

