using VpuSimulator.Application.Security;

namespace VpuSimulator.Api.Hosting;

/// <summary>
/// Gom mọi nguồn cấu hình địa chỉ lắng nghe cho Control API (Api:Listen và Kestrel:Endpoints:*:Url, vốn có ưu tiên cao hơn UseUrls).
/// </summary>
public static class ApiListenCheck
{
    public const string DefaultListen = "http://127.0.0.1:18080";

    /// <summary>Mỗi nguồn cấu hình địa chỉ: (khoá, giá trị).</summary>
    public static IEnumerable<(string Key, string Url)> Sources(IConfiguration configuration)
    {
        yield return ("Api:Listen", configuration["Api:Listen"] ?? DefaultListen);

        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            var url = endpoint["Url"];
            if (!string.IsNullOrWhiteSpace(url))
                yield return ($"Kestrel:Endpoints:{endpoint.Key}:Url", url);
        }
    }

    /// <summary>Các nguồn đang mở ra ngoài loopback. Rỗng = an toàn (hoặc đã có token thì không cần gọi).</summary>
    public static IReadOnlyList<(string Key, string Url)> NonLoopback(IConfiguration configuration) =>
        Sources(configuration).Where(s => !ListenAddress.IsLoopbackOnly(s.Url)).ToList();
}

