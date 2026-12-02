namespace VpuSimulator.Api.Hosting;

/// <summary>FR-CFG-6: che secret bằng *** (secret rỗng giữ nguyên rỗng)</summary>
public static class ConfigMask
{
    private static readonly string[] SecretWords = ["password", "secret", "token", "key"];

    public static bool IsSecretKey(string path)
    {
        var last = path[(path.LastIndexOf(':') + 1)..];
        return SecretWords.Any(w => last.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    public static string Value(string path, string? value) =>
        string.IsNullOrEmpty(value) ? "" : IsSecretKey(path) ? "***" : value;
}

