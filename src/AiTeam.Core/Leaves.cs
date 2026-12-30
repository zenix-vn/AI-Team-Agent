using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

/// <summary>Một khung hạn mức mà CLI báo. Name: "5 giờ", "tuần"... Used: phần đã dùng, từ 0 tới 1. Model: chỉ tính cho model này, null là cả tài khoản.</summary>
public record LimitWindow(string Name, double Used, DateTimeOffset? ResetsAt, string? Model = null, bool Blocked = false);

public enum LeaveReason { Quota, SignedOut, Offline, Overloaded }

/// <summary>
/// Một AI đang nghỉ, kéo theo mọi nhân viên dùng AI đó. Model null là nghỉ cả AI. Until null là chưa biết ngày về (cần người dùng xử lý).
/// Estimated: CLI không nói giờ hồi nên app tự hẹn giờ thử lại.
/// </summary>
public record Leave(AgentKind Agent, string? Model, LeaveReason Reason, DateTimeOffset Since, DateTimeOffset? Until, bool Estimated, string Detail);

public record LeaveState(List<Leave> Current, List<Leave> Past, Dictionary<AgentKind, List<LimitWindow>> Health);

/// <summary>
/// Sổ nghỉ của công ty: AI hết hạn mức, mất đăng nhập, mất mạng hay quá tải thì nghỉ tới một giờ dự kiến, hết giờ tự đi làm lại.
/// Dùng chung cho mọi dự án và nhớ qua các lần mở app.
/// </summary>
public partial class LeaveBook(string? file = null)
{
    public const double Tired = 0.9;
    readonly object _lock = new();
    LeaveState _state = Load(file);

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    public Func<TimeSpan, CancellationToken, Task> Sleep { get; init; } = Task.Delay;
    public event Action? Changed;

    static LeaveState Load(string? file)
    {
        try
        {
            if (file != null && JsonSerializer.Deserialize<LeaveState>(File.ReadAllText(file)) is { Current: not null, Past: not null, Health: not null } s) return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* sổ hỏng thì mở sổ mới */ }
        return new([], [], []);
    }

    void Save()
    {
        if (file == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicJson.Write(file, _state);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* không ghi được thì vẫn dùng bản trong bộ nhớ */ }
    }

    // Ai tới giờ thì đi làm lại.
    void Return()
    {
        var back = _state.Current.Where(l => l.Until <= Now()).ToList();
        if (back.Count == 0) return;
        _state.Current.RemoveAll(back.Contains);
        Archive(back);
    }

    void Archive(IEnumerable<Leave> done)
    {
        _state.Past.InsertRange(0, done);
        if (_state.Past.Count > 30) _state.Past.RemoveRange(30, _state.Past.Count - 30);
        Save();
    }

    public IReadOnlyList<Leave> Current { get { lock (_lock) { Return(); return _state.Current.ToArray(); } } }
    public IReadOnlyList<Leave> Past { get { lock (_lock) { Return(); return _state.Past.ToArray(); } } }

    static bool SameModel(string? limited, string? model) => limited == null || model != null && model.Contains(limited, StringComparison.OrdinalIgnoreCase);

    public Leave? Of(AgentKind agent, string? model) =>
        Current.Where(l => l.Agent == agent && SameModel(l.Model, model)).OrderByDescending(l => l.Until ?? DateTimeOffset.MaxValue).FirstOrDefault();

    /// <summary>Các khung hạn mức còn hiệu lực. Khung đã qua giờ hồi thì coi như đầy lại.</summary>
    public IReadOnlyList<LimitWindow> Health(AgentKind agent)
    {
        lock (_lock)
            return _state.Health.GetValueOrDefault(agent, []).Select(w => w.ResetsAt <= Now() ? w with { Used = 0, Blocked = false, ResetsAt = null } : w).ToArray();
    }

    /// <summary>Gọi đi làm lại trước hạn, ví dụ sau khi người dùng đăng nhập lại hoặc mua thêm hạn mức.</summary>
    public void Recall(AgentKind agent, LeaveReason? only = null)
    {
        lock (_lock)
        {
            var back = _state.Current.Where(l => l.Agent == agent && (only == null || l.Reason == only)).ToList();
            if (back.Count == 0) return;
            _state.Current.RemoveAll(back.Contains);
            Archive(back.Select(l => l with { Until = Now() }));
        }
        Changed?.Invoke();
    }

    /// <summary>Ghi nhận sau mỗi lượt gọi. Trả về đơn nghỉ mới, hoặc null nếu AI vẫn đi làm (hoặc đã có đơn rồi).</summary>
    public Leave? Note(AgentKind agent, string? model, AgentResult result)
    {
        Leave? added = null;
        lock (_lock)
        {
            if (result.Limits is { Count: > 0 } limits)
            {
                _state.Health[agent] = [.. limits];
                Save();
            }
            if (!result.Ok && Diagnose(agent, model, result, Now()) is { } leave)
            {
                Return();
                var same = _state.Current.FirstOrDefault(l => l.Agent == agent && l.Model == leave.Model);
                if (same == null) added = leave;
                // Người cùng AI báo sau, chỉ sửa đơn nếu biết giờ về chính xác hơn.
                if (same == null || same.Estimated && !leave.Estimated)
                {
                    _state.Current.Remove(same!);
                    _state.Current.Add(same == null ? leave : leave with { Since = same.Since });
                    Save();
                }
            }
        }
        Changed?.Invoke();
        return added;
    }

    [GeneratedRegex(@"not your usage limit|overloaded|\b529\b|\b503\b|at capacity|high demand|temporarily (unavailable|limiting)", RegexOptions.IgnoreCase)]
    private static partial Regex Busy();
    [GeneratedRegex(@"hit your [\w\s-]{0,24}limit|usage limit|limit reached\|\d+|(?<!disk |generation )quota|RESOURCE_EXHAUSTED|rate.?limit|too many requests|\b429\b|out of (usage )?credits|exhausted your", RegexOptions.IgnoreCase)]
    private static partial Regex Spent();
    [GeneratedRegex(@"not logged in|run /login|log ?in again|sign ?in again|\b401\b|unauthori[sz]ed|authentication|token (has )?(expired|been revoked)|refresh token", RegexOptions.IgnoreCase)]
    private static partial Regex Locked();
    [GeneratedRegex(@"ENOTFOUND|ECONN|EAI_AGAIN|no such host|could not resolve|dns error|connection (error|refused|reset|closed)|network (error|is unreachable)|stream disconnected|error sending request|unable to connect", RegexOptions.IgnoreCase)]
    private static partial Regex Cut();
    [GeneratedRegex(@"(?:(\d+)\s*d(?:ays?)?)?[\s,]*(?:(\d+)\s*h(?:ours?|rs?)?)?[\s,]*(?:(\d+)\s*m(?:in(?:ute)?s?)?)?[\s,]*(?:(\d+)(?:\.\d+)?\s*s(?:ec(?:ond)?s?)?)?", RegexOptions.IgnoreCase)]
    private static partial Regex Span();

    /// <summary>Đọc lỗi của CLI để biết vì sao nghỉ và khi nào về. Null: lỗi khác, không phải chuyện nghỉ.</summary>
    public static Leave? Diagnose(AgentKind agent, string? model, AgentResult r, DateTimeOffset now)
    {
        var text = r.Error ?? "";
        var blocked = r.Limits?.Where(l => l.Blocked || l.Used >= 0.999).ToList() ?? [];
        Leave Make(LeaveReason why, DateTimeOffset? until, bool guess, string? only = null) =>
            new(agent, only, why, now, until, guess, text.Length > 300 ? text[..300] + "…" : text);

        if (Busy().IsMatch(text)) return Make(LeaveReason.Overloaded, now.AddMinutes(3), true);
        if (Spent().IsMatch(text) || r.Limits?.Any(l => l.Blocked) == true)
        {
            var hit = blocked.Where(l => l.ResetsAt > now).OrderByDescending(l => l.ResetsAt).FirstOrDefault();
            // Gemini tính hạn mức theo từng model.
            var only = hit?.Model ?? (text.Contains("this model", StringComparison.OrdinalIgnoreCase) ? model : null);
            var until = hit?.ResetsAt ?? ReturnTime(text, now);
            return Make(LeaveReason.Quota, until ?? now.AddHours(1), until == null, only);
        }
        if (Locked().IsMatch(text)) return Make(LeaveReason.SignedOut, null, false);
        if (Cut().IsMatch(text)) return Make(LeaveReason.Offline, now.AddMinutes(3), true);
        return null;
    }

    /// <summary>Tìm giờ hồi trong câu báo lỗi, ví dụ "reset after 3h2m1s", "try again in 2 days 3 hours", "resets 3pm", "limit reached|1798650000".</summary>
    public static DateTimeOffset? ReturnTime(string text, DateTimeOffset now)
    {
        if (Regex.Match(text, @"\|(\d{10})\b") is { Success: true } epoch) return DateTimeOffset.FromUnixTimeSeconds(long.Parse(epoch.Groups[1].Value)).ToOffset(now.Offset);
        if (Regex.Match(text, @"(?:resets?|again|retry)\s+(?:in|after)\s+(.{1,60})", RegexOptions.IgnoreCase) is { Success: true } rel)
        {
            var m = Span().Match(rel.Groups[1].Value);
            int N(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
            var span = new TimeSpan(N(1), N(2), N(3), N(4));
            if (span > TimeSpan.Zero) return now + span;
        }
        if (Regex.Match(text, @"(?:resets?|again)\s+(?:at\s+|on\s+)?((?:[A-Z][a-z]{2,8}\s+\d{1,2}(?:st|nd|rd|th)?,?\s*(?:\d{4},?\s*)?(?:at\s+)?)?\d{1,2}(?::\d{2})?\s*(?:am|pm)?)", RegexOptions.IgnoreCase) is { Success: true } abs)
        {
            var raw = Regex.Replace(abs.Groups[1].Value, @"(?<=\d)(st|nd|rd|th)|,|\bat\b", " ", RegexOptions.IgnoreCase);
            raw = Regex.Replace(raw, @"\s+", " ").Trim();
            var hasDay = char.IsLetter(raw[0]);
            var year = Regex.IsMatch(raw, @"\b\d{4}\b");
            raw = Regex.Replace(raw, @"\b(\d{1,2})\s?(am|pm)$", "$1:00 $2", RegexOptions.IgnoreCase);
            if (hasDay && !year) raw = Regex.Replace(raw, @"^(\S+ \d{1,2})", $"$1 {now.Year}");
            if (Regex.IsMatch(raw, @":\d{2}") && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var at))
            {
                var t = hasDay ? new DateTimeOffset(at, now.Offset) : new DateTimeOffset(now.Date + at.TimeOfDay, now.Offset);
                if (t <= now) t = hasDay ? t.AddYears(1) : t.AddDays(1);
                // Hạn mức dài nhất của ba hãng là theo tuần, xa hơn thế là đọc nhầm.
                if (t - now < TimeSpan.FromDays(32)) return t;
            }
        }
        return null;
    }

    public static string Why(LeaveReason r) => r switch
    {
        LeaveReason.Quota => "nghỉ ốm, hết hạn mức", LeaveReason.SignedOut => "nghỉ, cần đăng nhập lại", LeaveReason.Offline => "mất liên lạc, lỗi mạng", _ => "nghỉ giải lao, máy chủ quá tải"
    };

    /// <summary>"về lúc 15:30", "về lúc 09:00 ngày 02/01", hoặc "chưa rõ ngày về".</summary>
    public string When(Leave l) => l.Until is not { } u ? "chưa rõ ngày về"
        : (l.Estimated ? "thử lại lúc " : "về lúc ") + Clock(u);

    public string Clock(DateTimeOffset u)
    {
        var local = u.ToOffset(Now().Offset);
        // Trong vòng nửa ngày thì chỉ cần giờ là đủ hiểu.
        return local.Date == Now().Date || (u - Now()).Duration() < TimeSpan.FromHours(12) ? local.ToString("HH:mm") : local.ToString("HH:mm 'ngày' dd/MM", CultureInfo.InvariantCulture);
    }
}

/// <summary>Đọc hạn mức của Codex: `codex exec --json` không in ra, nhưng file phiên trên máy có ghi.</summary>
public static class CodexLimits
{
    public static List<LimitWindow>? Read(string sessionId)
    {
        try
        {
            var root = Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"), "sessions");
            if (!Directory.Exists(root) || !Guid.TryParse(sessionId, out _)) return null;
            var file = Directory.EnumerateFiles(root, $"*{sessionId}.jsonl", SearchOption.AllDirectories).FirstOrDefault();
            if (file == null) return null;
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            s.Seek(-Math.Min(s.Length, 400_000), SeekOrigin.End);
            var line = new StreamReader(s).ReadToEnd().Split('\n').LastOrDefault(l => l.Contains("\"rate_limits\":{"));
            return line == null ? null : Parse(line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static List<LimitWindow>? Parse(string line)
    {
        var a = line.IndexOf("\"rate_limits\":{", StringComparison.Ordinal);
        if (a < 0) return null;
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(line[(a + "\"rate_limits\":".Length)..]));
            using var doc = JsonDocument.ParseValue(ref reader);
            var list = new List<LimitWindow>();
            foreach (var name in new[] { "primary", "secondary" })
                if (doc.RootElement.TryGetProperty(name, out var w) && w.ValueKind == JsonValueKind.Object && w.TryGetProperty("used_percent", out var used))
                {
                    var minutes = w.TryGetProperty("window_minutes", out var wm) && wm.TryGetInt64(out var n) ? n : 0;
                    DateTimeOffset? reset = w.TryGetProperty("resets_at", out var at) && at.TryGetInt64(out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
                    list.Add(new(NameOf(minutes), used.GetDouble() / 100, reset, null, used.GetDouble() >= 100));
                }
            return list;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    static string NameOf(long minutes) => minutes == 10080 ? "tuần" : minutes >= 1440 ? $"{minutes / 1440} ngày" : minutes >= 60 ? $"{minutes / 60} giờ" : $"{minutes} phút";
}
