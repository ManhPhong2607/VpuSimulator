namespace VpuSimulator.Application.Options;

/// <summary>các trần an toàn cho Control API. Giá trị chữ (thời lượng) đọc bằng DurationParser.</summary>
public sealed class LimitsOptions
{
    public long MaxRequestBodyBytes { get; set; } = 16L * 1024 * 1024;   // SRS FR-API-5
    public int MaxIdentities { get; set; } = 64;
    public int MaxTasksPerIdentity { get; set; } = 256;
    public int MaxRulesPerTask { get; set; } = 32;
    public int MaxProfiles { get; set; } = 64;
    public string MinHeartbeat { get; set; } = "500ms";
    public string MinProfileInterval { get; set; } = "10ms";
}

