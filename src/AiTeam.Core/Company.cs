using System.Text;
using System.Text.Json;

namespace AiTeam.Core;

public enum Phase { Design, Slice, Build }

/// <summary>After: việc phải xong trước. Covers: mã yêu cầu mà việc này đáp ứng. Continues: mã việc cũ cần làm tiếp (khi sửa).
/// Phase: thiết kế giao diện, rồi cắt giao diện thành asset và mockup, rồi mới lập trình.</summary>
public record WorkItem(string Id, string Staff, string Title, string Brief, bool ReadOnly, string[] After, string[] Covers, string? Continues = null, Phase Phase = Phase.Build);

/// <summary>Bản thiết kế dự án (Design) và phân công của giám đốc. Tasks rỗng và Answer có nội dung nghĩa là giám đốc trả lời luôn.</summary>
public record WorkPlan(Level Level, string Summary, List<WorkItem> Tasks, List<string> Reviewers, string? Answer, string Design = "");

/// <summary>Bản thiết kế dự án trình khách trước khi chia việc. Interface: dự án có làm giao diện. Changes: đã sửa gì so với bản trước.</summary>
public record Proposal(Level Level, string Summary, string Design, bool Interface, string Changes, string? Answer);

/// <summary>Scope: góp ý của khách làm thay đổi yêu cầu, nên phòng phân tích phải bổ sung hồ sơ.</summary>
public record Verdict(bool Approve, string Reason, List<WorkItem> Fixes, Dictionary<string, (bool Ok, string Note)> Checks, bool Scope = false);

/// <summary>Kết quả phân tích. Small: việc nhỏ một người làm trọn, khỏi cần giám đốc lập kế hoạch. Changes: đã sửa gì so với bản trước.</summary>
public record Intake(ProjectBrief Brief, Level Level, string Notes, WorkItem? Small, string? Answer, string Changes = "");

public partial class TeamRunner
{
    const int MaxTasks = 12;
    const int MaxReportChars = 6000;

    static JsonElement? FindJson(string text)
    {
        int a = text.IndexOf('{'), b = text.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try
        {
            using var doc = JsonDocument.Parse(text[a..(b + 1)], new JsonDocumentOptions { AllowTrailingCommas = true });
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

    static bool True(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : [];

    static List<string> Strings(JsonElement e, string name) =>
        Items(e, name).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x != "").ToList();

    static WorkItem ReadItem(JsonElement t) => new(Text(t, "id"), Text(t, "staff"), Text(t, "title") is { Length: > 0 } title ? title : "Việc chưa đặt tên",
        Text(t, "brief"), True(t, "readOnly"), [.. Strings(t, "after")], [.. Strings(t, "covers")], Text(t, "task") is { Length: > 0 } old ? old : null, Text(t, "phase").ToLowerInvariant() switch { "design" => Phase.Design, "slice" => Phase.Slice, _ => Phase.Build });

    static List<Requirement> ReadRequirements(JsonElement j) => Items(j, "requirements").Where(r => Text(r, "title") != "")
        .Select((r, i) => new Requirement(Text(r, "id") is { Length: > 0 } id ? id : $"R{i + 1}", Text(r, "title"), Text(r, "accept"))).DistinctBy(r => r.Id).ToList();

    public static WorkPlan? ParsePlan(string text)
    {
        if (FindJson(text) is not { } j) return null;
        var tasks = Arrange(Items(j, "tasks").Where(t => Text(t, "brief") != "").Take(MaxTasks).Select(ReadItem));
        var answer = Text(j, "answer");
        if (tasks.Count == 0 && answer == "") return null;
        return new(ReadLevel(j), Text(j, "summary"), tasks, Strings(j, "reviewers"), answer == "" ? null : answer, Text(j, "design"));
    }

    public static Proposal? ParseProposal(string text)
    {
        if (FindJson(text) is not { } j) return null;
        var (summary, design, answer) = (Text(j, "summary"), Text(j, "design"), Text(j, "answer"));
        if (summary == "" && design == "" && answer == "") return null;
        return new(ReadLevel(j), summary, design, True(j, "interface"), Listed(j), answer != "" && design == "" ? answer : null);
    }

    static string Listed(JsonElement j) => string.Join("\n", Strings(j, "changes").Select(c => "- " + c));

    /// <summary>Kết quả kiểm thử, hoặc null nếu tester không trả về đúng định dạng.</summary>
    public static List<TestCase>? ParseTests(string text)
    {
        if (FindJson(text) is not { } j) return null;
        var cases = Items(j, "cases").Where(c => Text(c, "title") != "").Select(c => new TestCase(Text(c, "req"), Text(c, "title"), True(c, "ok"), Text(c, "note"))).ToList();
        return cases.Count == 0 ? null : cases;
    }

    static Level ReadLevel(JsonElement j) => Text(j, "level").ToLowerInvariant() switch { "easy" => Level.Easy, "hard" => Level.Hard, _ => Level.Medium };

    public static Intake? ParseIntake(string text)
    {
        if (FindJson(text) is not { } j) return null;
        var brief = new ProjectBrief(Text(j, "name"), Text(j, "description"), Strings(j, "goals"), ReadRequirements(j), Strings(j, "assumptions"));
        var small = j.TryGetProperty("small", out var s) && Text(s, "brief") != "" && ReadLevel(j) == Level.Easy
            ? ReadItem(s) with { Id = "T1", After = [], ReadOnly = false, Covers = [.. brief.Requirements.Select(r => r.Id)] } : null;
        var answer = Text(j, "answer");
        if (brief.Description == "" && brief.Requirements.Count == 0 && answer == "") return null;
        return new(brief, ReadLevel(j), Text(j, "notes"), small, answer != "" && brief.Requirements.Count == 0 && small == null ? answer : null, Listed(j));
    }

    /// <summary>Xếp việc sao cho việc nào cũng đứng sau những việc nó cần. Mã trùng, mã lạ và vòng lặp được gỡ bỏ.</summary>
    public static List<WorkItem> Arrange(IEnumerable<WorkItem> items)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var left = items.Select((t, i) =>
        {
            var id = t.Id;
            for (var n = i + 1; id == "" || !used.Add(id); n++) id = $"T{n}";
            return t with { Id = id };
        }).ToList();
        left = left.Select(t => t with { After = [.. t.After.Select(a => left.FirstOrDefault(x => x.Id.Equals(a, StringComparison.OrdinalIgnoreCase))?.Id)
            .OfType<string>().Where(a => a != t.Id).Distinct()] }).ToList();
        var done = new List<WorkItem>();
        while (left.Count > 0)
        {
            var next = left.FirstOrDefault(t => t.After.All(a => done.Any(d => d.Id == a)));
            var chosen = next ?? left[0];
            left.Remove(chosen);
            done.Add(next ?? chosen with { After = [.. chosen.After.Where(a => done.Any(d => d.Id == a))] });
        }
        return done;
    }

    public static Verdict? ParseVerdict(string text)
    {
        if (FindJson(text) is not { } j) return null;
        var checks = new Dictionary<string, (bool, string)>();
        foreach (var r in Items(j, "requirements")) if (Text(r, "id") is { Length: > 0 } id) checks[id] = (True(r, "ok"), Text(r, "note"));
        var fixes = Items(j, "fixes").Where(f => Text(f, "brief") != "").Take(MaxTasks).Select(ReadItem).ToList();
        if (fixes.Count == 0 && Text(j, "brief") != "") fixes.Add(ReadItem(j) with { Title = "Sửa theo góp ý" });
        return Text(j, "decision").ToLowerInvariant() switch
        {
            "approve" => new(true, Text(j, "reason"), [], checks),
            "fix" => new(false, Text(j, "reason"), fixes, checks, True(j, "scope")),
            _ => null
        };
    }

    static Pick PickFor(Staff s, TeamOptions o) =>
        o.Models.TryGetValue(s.Agent, out var forced) && !string.IsNullOrWhiteSpace(forced) ? new(forced, null) : o.Catalog!.Usable(s.Agent, s.Pick);

    static string Cut(string t, int max) => t.Length <= max ? t : t[..max] + "\n[đã cắt bớt]";

    static string Roster(TeamOptions o)
    {
        var sb = new StringBuilder();
        var away = new List<string>();
        foreach (var s in o.Catalog!.Staff.Skip(1).Where(s => o.Available.Contains(s.Agent)))
        {
            if (o.Leaves!.Of(s.Agent, PickFor(s, o).Model) is { } off) { away.Add($"{s.Id} ({o.Leaves.When(off)})"); continue; }
            var price = o.Catalog.Models.FirstOrDefault(m => m.Agent == s.Agent && m.Id == s.Model);
            sb.AppendLine($"- {s.Id}: {s.Title}, {s.Dept}, hãng {s.Agent}, model {s.Model} ({s.Effort})" +
                (price == null ? "" : FormattableString.Invariant($", giá ${price.Input}/${price.Output}")) +
                $". {s.Duties}." + (s.CanWrite ? "" : " [chỉ đọc]") + (s.CanReview ? " [review được]" : ""));
        }
        foreach (var a in o.Available)
            if (o.Leaves!.Out(a) is { Model: not null } spent)
                sb.AppendLine($"Lưu ý: hãng {a} vừa báo hết hạn mức chung của tài khoản ({o.Leaves.When(spent)}), nên ưu tiên giao cho người của hãng khác.");
            else if (o.Leaves.Health(a).Where(w => w.Used >= LeaveBook.Tired).OrderByDescending(w => w.Used).FirstOrDefault() is { } low && o.Leaves.Of(a, null) == null)
                sb.AppendLine($"Lưu ý: hãng {a} sắp hết hạn mức {low.Name} (đã dùng {low.Used:P0}), nên giao ít việc.");
        if (away.Count > 0) sb.AppendLine("ĐANG NGHỈ, đừng giao việc (trừ khi không ai khác làm được): " + string.Join(", ", away));
        return sb.ToString();
    }

    const string LevelGuide = "level: easy là sửa nhỏ rõ ràng; medium là tính năng hay lỗi thông thường; hard là nhiều phần liên quan, " +
        "hoặc đụng tới bảo mật, thanh toán, dữ liệu có thể mất, chạy song song, phần cứng.";

    async Task<TeamResult> CompanyAsync(string task, Workspace ws, TeamOptions o, CancellationToken ct)
    {
        var board = new BoardKeeper(task == "" ? "Hợp nhất với bản mới của project" : task, onBoard);
        var company = new CompanyRun(this, board, task, ws, o, ct);
        try
        {
            var r = await company.RunAsync();
            await company.ImproveAsync(r);
            board.Finish(r.Outcome is Outcome.Approved or Outcome.Answered or Outcome.NotReviewed, r.Summary);
            return r;
        }
        catch (Exception e)
        {
            board.Finish(false, e is OperationCanceledException ? "Đã dừng theo yêu cầu của chủ đầu tư." : e.Message);
            throw;
        }
        finally { await company.CloseAsync(); }
    }

    void Say(string title, string text) => onStage(title, text);
    void Work(string job, AgentEvent e) => onWork?.Invoke(job, e);
    Func<CompanyBoard, CancellationToken, Task<string?>>? Approval => onApproval;
}
