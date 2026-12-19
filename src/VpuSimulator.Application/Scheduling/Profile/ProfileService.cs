using VpuSimulator.Application.Options;

namespace VpuSimulator.Application.Scheduling;

public enum ProfileOutcome
{
    Done,
    NotFound,
    Duplicate,   // đã có profile tên này
    Invalid,     // dữ liệu sai (Message liệt kê lỗi) hoặc thao tác không áp dụng được
    Protected,   // profile mặc định hệ thống hoặc profile có sẵn: không xoá được
    InUse,       // đang có unit hoặc identity dùng: không xoá được
    LimitReached,   // đã đủ Limits:MaxProfiles
}

public sealed record ProfileResult(
    ProfileOutcome Outcome,
    SimulationProfile? Profile = null,
    string? Message = null,
    int UnitsUpdated = 0);

// Endpoint chỉ việc đổi kết quả thành mã HTTP
public sealed class ProfileService(ProfileCatalog catalog, IUnitRegistry units, LimitsSettings? limits = null)
{
    private readonly LimitsSettings _limits = limits ?? LimitsSettings.Unlimited;
    // Các thao tác sửa kho chạy lần lượt, tránh hai yêu cầu xen vào giữa việc kiểm tra và việc ghi
    private readonly object _gate = new();

    // Sàn nhịp, tránh profile làm unit tick liên tục tới treo CPU. Kiểm cả interval lẫn tốc độ cao nhất của ramp
    private string? BelowFloor(SimulationProfile profile)
    {
        if (profile.Interval < _limits.MinProfileInterval)
        {
            return $"interval {profile.Interval.TotalSeconds:0.######} s nhỏ hơn mức tối thiểu {_limits.MinProfileInterval.TotalMilliseconds:0.###} ms (Limits:MinProfileInterval)";
        }

        // Ramp thay interval khi tính nhịp (FR-SIM-10), nên tốc độ cao nhất của nó cũng phải tôn trọng sàn
        if (profile.RampPeakRate() is { } peak && 1d / peak < _limits.MinProfileInterval.TotalSeconds)
        {
            return $"ramp có tốc độ tối đa {peak:0.######} tick/s, tức mỗi {1000d / peak:0.######} ms một tick, " +
                   $"nhỏ hơn mức tối thiểu {_limits.MinProfileInterval.TotalMilliseconds:0.###} ms (Limits:MinProfileInterval)";
        }

        return null;
    }

    public ProfileResult Create(string name, ProfileInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        
        var nameError = ProfileNameRules.Check(name);
        if (nameError is not null)
        {
            return new ProfileResult(ProfileOutcome.Invalid, Message: nameError);
        }

        if (!input.TryBuild(name, out var profile, out var errors))
        {
            return Invalid(errors);
        }

        var tooFast = BelowFloor(profile!);
        if (tooFast is not null)
        {
            return new ProfileResult(ProfileOutcome.Invalid, Message: tooFast);
        }

        lock (_gate)
        {
            // Đếm cả hai profile có sẵn (normal, storm); tên trùng vẫn báo Duplicate trước khi báo đầy
            if (!catalog.Contains(name) && catalog.Names().Count >= _limits.MaxProfiles)
            {
                return new ProfileResult(ProfileOutcome.LimitReached,
                    Message: $"Đã đủ {_limits.MaxProfiles} profile (Limits:MaxProfiles, tính cả normal và storm). Xoá bớt hoặc nâng giới hạn trong cấu hình.");
            }

            return catalog.TryAdd(profile!)
                ? new ProfileResult(ProfileOutcome.Done, profile)
                : new ProfileResult(ProfileOutcome.Duplicate, Message: $"Profile '{name}' đã tồn tại.");
        }
    }

    // Ghi đè TOÀN BỘ định nghĩa và cập nhật luôn các unit đang dùng (quyết định D2)
    public ProfileResult Update(string name, ProfileInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.TryBuild(name, out var profile, out var errors))
        {
            return Invalid(errors);
        }

        var tooFast = BelowFloor(profile!);
        if (tooFast is not null)
        {
            return new ProfileResult(ProfileOutcome.Invalid, Message: tooFast);
        }

        lock (_gate)
        {
            if (!catalog.TryReplace(profile!))
            {
                return NotFound(name);
            }

            var updated = units.RefreshProfile(profile!);
            return new ProfileResult(ProfileOutcome.Done, profile, UnitsUpdated: updated);
        }
    }

    public ProfileResult Delete(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_gate)
        {
            if (!catalog.Contains(name))
            {
                return NotFound(name);
            }

            if (catalog.IsSystemDefault(name))
            {
                return new ProfileResult(ProfileOutcome.Protected,
                    Message: $"Profile '{name}' là profile mặc định của hệ thống, không xoá được.");
            }

            if (ProfileCatalog.IsBuiltin(name))
            {
                return new ProfileResult(ProfileOutcome.Protected,
                    Message: $"Profile '{name}' là profile có sẵn, không xoá được. Dùng reset để khôi phục giá trị gốc.");
            }

            var usage = units.UsageOfProfile(name);
            if (usage.Units > 0 || usage.Identities > 0)
            {
                return new ProfileResult(ProfileOutcome.InUse,
                    Message: $"Profile '{name}' đang được dùng bởi {usage.Units} unit và {usage.Identities} identity. " +
                             "Đổi profile của chúng trước khi xoá.");
            }

            catalog.TryRemove(name);
            return new ProfileResult(ProfileOutcome.Done);
        }
    }

    /// <summary>
    /// Tra profile theo tên rồi chạy `use` với đúng định nghĩa đó, TRONG cùng khoá với Create/Update/Delete/Reset.
    /// Nhờ vậy giữa lúc tra và lúc dùng không có Delete hay Update nào chen vào. false nếu không có profile.
    /// Chỉ làm việc nhanh trong `use` (đang giữ khoá).
    /// </summary>
    public bool TryUse(string name, Action<SimulationProfile> use)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(use);

        lock (_gate)
        {
            var profile = catalog.Get(name);
            if (profile is null)
            {
                return false;
            }

            use(profile);
            return true;
        }
    }

    /// <summary>
    /// Áp profile cho các unit theo phạm vi (FR-SIM-9): tra và áp dụng trong cùng khoá. NotFound nếu không có profile.
    /// appId/taskId để null nghĩa là mọi unit; task phải đi kèm app_id (người gọi đã kiểm).
    /// </summary>
    public ProfileResult Apply(string name, string? appId = null, string? taskId = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_gate)
        {
            var profile = catalog.Get(name);
            if (profile is null)
            {
                return NotFound(name);
            }

            var updated = units.ApplyProfile(profile, appId, taskId);
            return new ProfileResult(ProfileOutcome.Done, profile, UnitsUpdated: updated);
        }
    }

    // Khôi phục giá trị gốc theo SRS FR-SIM-6 (quyết định D4). Chỉ normal và storm
    public ProfileResult Reset(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (_gate)
        {
            if (!catalog.Contains(name))
            {
                return NotFound(name);
            }

            // Tên có tồn tại nhưng là profile tuỳ chỉnh: không có "giá trị gốc" để khôi phục
            if (!SimulationProfiles.Defaults.TryGetValue(name, out var original))
            {
                return new ProfileResult(ProfileOutcome.Invalid,
                    Message: $"Chỉ khôi phục được profile có sẵn ({string.Join(", ", SimulationProfiles.Defaults.Keys)}).");
            }

            catalog.TryReplace(original);
            var updated = units.RefreshProfile(original);
            return new ProfileResult(ProfileOutcome.Done, original, UnitsUpdated: updated);
        }
    }

    private static ProfileResult Invalid(IReadOnlyList<string> errors) =>
        new(ProfileOutcome.Invalid, Message: string.Join("; ", errors));

    private static ProfileResult NotFound(string name) =>
        new(ProfileOutcome.NotFound, Message: $"Không có profile '{name}'.");
}