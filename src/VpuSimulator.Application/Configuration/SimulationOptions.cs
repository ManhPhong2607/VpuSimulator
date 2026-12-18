namespace VpuSimulator.Application.Configuration;

/// <summary>Mục Simulation:* (SRS Phụ lục A). Mặc định theo bảng SRS. Seed không đổi được lúc runtime (FR-CFG-7).</summary>
public sealed class SimulationOptions
{
    public long Seed { get; set; }                                   
    public FixedValuesOptions FixedValues { get; set; } = new();     
    public bool EmitTypeDiscriminators { get; set; }                 
    public string CorrelationTtl { get; set; } = "1h";               
    public int CorrelationMax { get; set; } = 100_000;               
    public double IllegalStopDeactivateChance { get; set; } = 0.35;  
    public double TrafficSignalDiscardChance { get; set; } = 0.75;   
}

/// <summary>simulation.fixed_values.* (FR-GEN-5): cố định object_label, text định danh và ref_id để VMS kiểm chứng.</summary>
public sealed class FixedValuesOptions
{
    public bool Enabled { get; set; }
    public string? ObjectLabel { get; set; }
    public string? PlateText { get; set; }
    public string? RefId { get; set; }
}
