using System.IO;
using System.Text.Json;
using AiTeam.Core;

namespace AiTeam;

public class Settings
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiTeam");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public string Project { get; set; } = "";
    public List<string> Recent { get; set; } = [];
    public List<AgentKind> Disabled { get; set; } = [];
    public Dictionary<AgentKind, string> Models { get; set; } = [];
    public int Mode { get; set; }
    /// <summary>Dùng cho chế độ một AI làm; null là để app chọn.</summary>
    public AgentKind? Worker { get; set; }
    public int Rounds { get; set; } = 2;
    /// <summary>Tuỳ chọn: file JSON dạng {"projects":[{"path":"..."}]} để hiện sẵn danh sách project.</summary>
    public string HubFile { get; set; } = "";

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public IEnumerable<string> KnownProjects()
    {
        var hub = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(HubFile));
            foreach (var p in doc.RootElement.GetProperty("projects").EnumerateArray())
                if (p.GetProperty("path").GetString() is { } path) hub.Add(path);
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException or ArgumentException) { }
        return Recent.Concat(hub).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists);
    }
}
