namespace VpuSimulator.Application.Options;

public sealed class UploadOptions
{
    public int Workers { get; set; } = 4;
    public int QueueSize { get; set; } = 4096;
    public string OnFull { get; set; } = "block";
    public int MaxAttempts { get; set; } = 3;
    public string DelayMin { get; set; } = "60s";
    public string DelayMax { get; set; } = "300s";
    public bool Durable { get; set; }
    public string? StatePath { get; set; }
}

