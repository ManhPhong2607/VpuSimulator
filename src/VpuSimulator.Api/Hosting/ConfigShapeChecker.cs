using System.Collections;
using System.ComponentModel;
using System.Reflection;

namespace VpuSimulator.Api.Hosting;

//  Khung các khoá Log:* hợp lệ
internal sealed class LogConfigShape
{
    public string? Level { get; set; }
    public string? Format { get; set; }
    public string? File { get; set; }
    public int BufferSize { get; set; }
    public bool Verbose { get; set; }
    public int MaxBodyLog { get; set; }
}

// Khung các khoá Api:* hợp lệ
internal sealed class ApiConfigShape
{
    public string? Listen { get; set; }
    public string? Token { get; set; }
}

/// <summary>
/// FR-CFG-2/3/8: đối chiếu cây cấu hình với kiểu C#, GOM mọi lỗi (khoá lạ, giá trị sai kiểu) thay vì dừng ở lỗi đầu tiên
/// Mỗi lỗi nêu: khoá, giá trị nhận được (secret che), điều kiện mong đợi, tên biến môi trường tương ứng, nguồn
/// Hạn chế: chỉ biết các mục gốc trong Roots; mục gốc khác (Logging, AllowedHosts, Serilog...) bỏ qua
/// </summary>
public static class ConfigShapeChecker
{
    private static readonly (string Section, Type Type)[] Roots =
    [
        ("Messaging", typeof(Application.Options.MessagingOptions)),
        ("Scheduler", typeof(Application.Configuration.SchedulerOptions)),
        ("Simulation", typeof(Application.Configuration.SimulationOptions)),
        ("Profiles", typeof(Dictionary<string, Application.Configuration.ProfileOptions>)),
        ("Frames", typeof(Application.Options.FramesOptions)),
        ("ObjectStore", typeof(Application.Options.ObjectStoreOptions)),
        ("Upload", typeof(Application.Options.UploadOptions)),
        ("Log", typeof(LogConfigShape)),
        ("Api", typeof(ApiConfigShape)),
        ("Limits", typeof(Application.Options.LimitsOptions)),
    ];

    public static IReadOnlyList<string> Check(IConfiguration configuration)
    {
        var errors = new List<string>();
        foreach (var (name, type) in Roots)
        {
            var section = configuration.GetSection(name);
            if (section.Exists()) Walk(configuration, section, type, errors);
        }
        return errors;
    }

    private static void Walk(IConfiguration root, IConfigurationSection section, Type type, List<string> errors)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        var children = section.GetChildren().ToList();

        // Giá trị đơn: số, bool, chuỗi, enum, TimeSpan...
        if (IsLeaf(type))
        {
            if (children.Count > 0)
                errors.Add(Message(root, section, $"đây là nhóm khoá con, nhưng cần một giá trị {Describe(type)}"));
            else if (!string.IsNullOrEmpty(section.Value) && !CanConvert(type, section.Value))
                errors.Add(Message(root, section, $"không hợp lệ, cần {Describe(type)}"));
            return;
        }

        // Dictionary<string, T> hoặc List<T>: các khoá con đều có kiểu T
        if (TryGetItemType(type, out var itemType))
        {
            foreach (var child in children) Walk(root, child, itemType, errors);
            return;
        }

        // Đối tượng: mỗi khoá con phải là một thuộc tính ghi được của kiểu
        if (children.Count == 0)
        {
            if (!string.IsNullOrEmpty(section.Value))
                errors.Add(Message(root, section, "cần một nhóm khoá con, không phải một giá trị đơn"));
            return;
        }

        foreach (var child in children)
        {
            var prop = type.GetProperty(child.Key,
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is null || !prop.CanWrite)
            {
                var valid = string.Join(", ", type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.CanWrite).Select(p => p.Name));
                errors.Add(Message(root, child, $"khoá không xác định. Khoá hợp lệ ở mức này: {valid}"));
                continue;
            }
            Walk(root, child, prop.PropertyType, errors);
        }
    }

    private static bool IsLeaf(Type t) =>
        t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(TimeSpan)
        || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(Guid) || t == typeof(Uri);

    private static bool TryGetItemType(Type t, out Type itemType)
    {
        itemType = typeof(object);
        if (!t.IsGenericType) return false;
        var args = t.GetGenericArguments();
        if (args.Length == 2 && typeof(IDictionary).IsAssignableFrom(t)) { itemType = args[1]; return true; }
        if (args.Length == 1 && typeof(IEnumerable).IsAssignableFrom(t)) { itemType = args[0]; return true; }
        return false;
    }

    // Cùng cách .NET binder chuyển kiểu (TypeConverter, invariant culture), nên "hợp lệ" ở đây = binder cũng bind được
    private static bool CanConvert(Type t, string value)
    {
        if (t == typeof(string)) return true;
        if (t.IsEnum) return Enum.TryParse(t, value, ignoreCase: true, out _);
        try { return TypeDescriptor.GetConverter(t).ConvertFromInvariantString(value) is not null; }
        catch { return false; }
    }

    private static string Describe(Type t)
    {
        if (t == typeof(bool)) return "true hoặc false";
        if (t == typeof(double) || t == typeof(float) || t == typeof(decimal)) return "số thực (ví dụ 1.5)";
        if (t.IsPrimitive) return $"số nguyên ({t.Name})";
        if (t == typeof(TimeSpan)) return "khoảng thời gian dạng hh:mm:ss (ví dụ 00:00:30)";
        if (t.IsEnum) return "một trong: " + string.Join(", ", Enum.GetNames(t));
        return t.Name;
    }

    private static string Message(IConfiguration root, IConfigurationSection section, string detail)
    {
        var value = section.Value is null ? "" : $" = '{ConfigMask.Value(section.Path, section.Value)}'";
        var env = section.Path.Replace(":", "__");
        return $"{section.Path}{value}: {detail}. Biến môi trường: {env}. Nguồn: {SourceOf(root, section.Path)}.";
    }

    // Provider nào đang cung cấp giá trị thắng (provider thêm sau ghi đè provider thêm trước)
    private static string SourceOf(IConfiguration root, string path)
    {
        if (root is not IConfigurationRoot r) return "không rõ";
        foreach (var p in r.Providers.Reverse())
        {
            if (!p.TryGet(path, out _)) continue;
            var name = p.ToString() ?? "";
            if (name.Contains("EnvironmentVariables")) return "biến môi trường";
            if (name.Contains("CommandLine")) return "tham số dòng lệnh";
            if (name.Contains("Json"))
            {
                var a = name.IndexOf('\'');
                var b = name.LastIndexOf('\'');
                return a >= 0 && b > a ? $"file {name[(a + 1)..b]}" : "file JSON";
            }
            return name;
        }
        return "không rõ";
    }
}

