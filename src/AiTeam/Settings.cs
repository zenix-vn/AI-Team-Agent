using System.IO;
using System.Text.Json;
using AiTeam.Core;

namespace AiTeam;

public class Settings
{
    /// <summary>Đặt AITEAM_DATA_DIR để dùng một bộ dữ liệu riêng, ví dụ khi chạy thử.</summary>
    public static readonly string Dir = Environment.GetEnvironmentVariable("AITEAM_DATA_DIR") is { } dir && Path.IsPathFullyQualified(dir) ? dir : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiTeam");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public string Theme { get; set; } = "System";
    public string Project { get; set; } = "";
    public List<string> Recent { get; set; } = [];
    public List<AgentKind> Disabled { get; set; } = [];
    public Dictionary<AgentKind, string> Models { get; set; } = [];
    public int Mode { get; set; }
    /// <summary>Dùng cho chế độ một AI làm; null là để app chọn.</summary>
    public AgentKind? Worker { get; set; }
    public int Rounds { get; set; } = 2;
    /// <summary>Số nhân viên làm cùng lúc ở chế độ công ty.</summary>
    public int Parallel { get; set; } = 4;
    public bool ApprovePlan { get; set; } = true;
    /// <summary>Tuỳ chọn: file JSON dạng {"projects":[{"path":"..."}]} để hiện sẵn danh sách project.</summary>
    public string HubFile { get; set; } = "";
    /// <summary>Token bot Telegram, đã mã hoá bằng tài khoản Windows này. Rỗng là chưa dùng.</summary>
    public string TelegramToken { get; set; } = "";
    /// <summary>Tài khoản Telegram duy nhất được điều khiển app; 0 là chưa ghép.</summary>
    public long TelegramOwner { get; set; }
    public string TelegramOwnerName { get; set; } = "";
    public bool TelegramTasks { get; set; } = true;
    public bool TelegramSteps { get; set; } = true;
    /// <summary>Xong mỗi dự án thì họp rút kinh nghiệm và tự sửa quy trình, nhân sự.</summary>
    public bool Improve { get; set; } = true;
    /// <summary>Tự tải bản mới của app từ GitHub Releases.</summary>
    public bool AutoUpdate { get; set; } = true;

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        AtomicJson.Write(FilePath, this);
    }

    public IEnumerable<string> KnownProjects(bool includeRecent = true)
    {
        var hub = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(HubFile));
            foreach (var p in doc.RootElement.GetProperty("projects").EnumerateArray())
                if (p.GetProperty("path").GetString() is { } path) hub.Add(path);
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        return (includeRecent ? Recent : Enumerable.Empty<string>()).Concat(hub).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists);
    }
}
