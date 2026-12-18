using System.Diagnostics.CodeAnalysis;
using VpuSimulator.Application.Configuration;
using VpuSimulator.Application.Identity;
using VpuSimulator.Domain.RuleContracts;

namespace VpuSimulator.Application.Scheduling;

/// <summary>
/// Phần còn lại của Simulation:* sau khi kiểm tra: fixed values, xác suất follow-up, giới hạn correlation.
/// Application không biết FollowUpOptions (Rules) hay CorrelationOptions (Infrastructure); lớp Api đổi sang chúng.
/// </summary>
public sealed record SimulationTuning(
    FixedValues FixedValues,
    bool EmitTypeDiscriminators,
    TimeSpan CorrelationTtl,
    int CorrelationMax,
    double IllegalStopDeactivateChance,
    double TrafficSignalDiscardChance)
{
    public static bool TryResolve(
        SimulationOptions options,
        [NotNullWhen(true)] out SimulationTuning? tuning,
        out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(options);

        var found = new List<string>();

        CheckChance(options.IllegalStopDeactivateChance, "Simulation:IllegalStopDeactivateChance");
        CheckChance(options.TrafficSignalDiscardChance, "Simulation:TrafficSignalDiscardChance");

        // TTL ≤ 0 là hợp lệ: nghĩa là tắt ghi nhớ (FR-COR-4), nên chỉ lỗi cú pháp mới bị từ chối
        if (!DurationParser.TryParse(options.CorrelationTtl, out var ttl))
        {
            found.Add($"Simulation:CorrelationTtl = '{options.CorrelationTtl}': thời lượng không hợp lệ, ví dụ 30m, 1h (≤ 0 là tắt ghi nhớ).");
        }

        if (options.CorrelationMax <= 0)
        {
            found.Add($"Simulation:CorrelationMax = {options.CorrelationMax}: phải > 0.");
        }

        errors = found;
        if (found.Count > 0)
        {
            tuning = null;
            return false;
        }

        var fixedOptions = options.FixedValues ?? new FixedValuesOptions();
        var fixedValues = new FixedValues(
            fixedOptions.Enabled,
            NullIfBlank(fixedOptions.ObjectLabel),
            NullIfBlank(fixedOptions.PlateText),
            NullIfBlank(fixedOptions.RefId));

        tuning = new SimulationTuning(
            fixedValues,
            options.EmitTypeDiscriminators,
            ttl,
            options.CorrelationMax,
            options.IllegalStopDeactivateChance,
            options.TrafficSignalDiscardChance);
        return true;

        // Viết dạng phủ định để NaN cũng bị loại (mọi phép so sánh với NaN đều false)
        void CheckChance(double value, string key)
        {
            if (!(value >= 0 && value <= 1))
            {
                found.Add($"{key} = {value}: phải nằm trong [0, 1] (0 là tắt cơ chế).");
            }
        }

        static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
    }
}

