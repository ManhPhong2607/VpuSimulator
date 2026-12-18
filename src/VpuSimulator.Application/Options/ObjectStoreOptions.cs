namespace VpuSimulator.Application.Options;

public sealed class ObjectStoreOptions
{
    public string Endpoint { get; set; } = "localhost:9000";
    public string Bucket { get; set; } = "event";
    public bool UseSsl { get; set; }
    public string AccessKey { get; set; } = "minioadmin";
    public string SecretKey { get; set; } = "minioadmin";
}

