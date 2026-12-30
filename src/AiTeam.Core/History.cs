using System.Text.Json;

namespace AiTeam.Core;

public static class AtomicJson
{
    public static void Write<T>(string path, T value)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, value, new JsonSerializerOptions { WriteIndented = true });
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public record RunHistory(DateTimeOffset Started, TimeSpan Duration, string Project, TeamMode Mode,
    string Request, string Result, string Summary, double? EstimatedUsd);

public record HistoryEntry(string LogPath, RunHistory? Run)
{
    public override string ToString() => Run is { } r
        ? $"{r.Started:dd/MM/yyyy HH:mm} · {r.Result} · {r.Project} · {r.Request}"
        : Path.GetFileName(LogPath);
}

public class HistoryStore(string directory)
{
    public string CreateLog()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.md");
        File.Create(path).Dispose();
        return path;
    }

    public void Save(string log, RunHistory run) => AtomicJson.Write(Path.ChangeExtension(log, ".json"), run);

    public List<HistoryEntry> Read()
    {
        if (!Directory.Exists(directory)) return [];
        var entries = new List<HistoryEntry>();
        foreach (var log in Directory.GetFiles(directory, "*.md"))
        {
            var json = Path.ChangeExtension(log, ".json");
            if (!File.Exists(json)) entries.Add(new(log, null));
            else try
            {
                var run = JsonSerializer.Deserialize<RunHistory>(File.ReadAllText(json));
                if (run is { Started: var date, Project: not null, Result: not null, Request: not null, Summary: not null }
                    && date != default) entries.Add(new(log, run));
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return entries.OrderByDescending(x => x.Run?.Started ?? new DateTimeOffset(File.GetLastWriteTimeUtc(x.LogPath))).ToList();
    }
}
