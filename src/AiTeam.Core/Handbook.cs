using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

/// <summary>Một điều công ty đã học, đưa vào lời giao việc của đúng bước hoặc đúng người. Target: khoá trong Handbook.Stages, hoặc Id nhân sự. Project rỗng: do người dùng tự viết.
/// Model: thói quen riêng của một model, chỉ áp dụng khi chính model đó đang làm. Null là kinh nghiệm của công ty, AI nào tiếp quản cũng được thừa hưởng.</summary>
public record Rule(string Id, string Target, string Text, string Why, string Project, DateTimeOffset At, string? Model = null);

/// <summary>Ai đang giữ một vị trí. Before: AI giữ trước đó. New: vừa tiếp quản, chưa làm xong dự án nào nên còn được bàn giao kỹ.</summary>
public record Post(string Staff, AgentKind Agent, string Model, DateTimeOffset Since, string? Before = null, bool New = false);

/// <summary>Thành tích của một model ở một vị trí, để so sánh khi thay người.</summary>
public record Track(string Staff, string Model, int Jobs, int Failed, double Minutes, double Usd);

/// <summary>Một lần công ty tự sửa mình. Before null là thêm mới, After null là bỏ đi. Đủ dữ liệu để hoàn tác.</summary>
public record CompanyChange(string Id, DateTimeOffset At, string Project, string Title, string Why,
    Rule? RuleBefore = null, Rule? RuleAfter = null, Staff? StaffBefore = null, Staff? StaffAfter = null, bool Undone = false);

/// <summary>Kết quả đo được của một dự án, để biết thay đổi trước đó có ích không. Work: tổng giờ công. Changes: số thay đổi đang áp dụng lúc làm dự án.</summary>
public record ProjectScore(DateTimeOffset At, string Project, string Name, Level Level, Outcome Outcome, TimeSpan Work, double? Usd,
    int FixRounds, int Feedbacks, int TestsOk, int Tests, int FailedJobs, int Handovers, int Changes);

public record HandbookState(int Next, List<Rule> Rules, List<CompanyChange> Changes, List<ProjectScore> Projects, string Charter, List<Post> Posts, List<Track> Tracks);

public enum EditKind { Add, Edit, Remove }
public record RuleEdit(EditKind Kind, string Id, string Target, string Text, string Why, string Model = "");
/// <summary>Like: nhân viên mới theo mẫu của ai (lấy phòng ban và quyền của người đó). Chuỗi rỗng và Backup null là giữ nguyên.</summary>
public record StaffEdit(EditKind Kind, string Id, string Like, string Title, AgentKind? Agent, string Model, string Effort, string Duties, string[]? Backup, string Why);
public record Improvement(string Summary, List<RuleEdit> Rules, List<StaffEdit> Staff, List<string> Undo);

/// <summary>
/// Sổ tay công ty: bản sắc, kinh nghiệm của từng bước và từng vị trí, nhật ký tự thay đổi và kết quả các dự án.
/// Sổ thuộc về công ty chứ không thuộc về AI nào: đổi AI hay model thì người mới đọc sổ và làm tiếp. AI đề xuất, còn giới hạn nằm ở đây:
/// không đổi quyền, không đụng bước duyệt của khách, không đổi model của giám đốc, mỗi dự án chỉ sửa vài chỗ và chỗ nào cũng hoàn tác được.
/// </summary>
public partial class Handbook(string? file = null)
{
    /// <summary>Bản chất của công ty. Chỉ người dùng sửa được, các AI thì không.</summary>
    public const string DefaultCharter = "Chúng ta là một công ty phần mềm nhỏ, làm việc như một công ty thật. Hiểu đúng điều khách cần trước khi làm; khách duyệt rồi mới làm tiếp. " +
        "Làm gọn, đúng, dễ dùng, không thêm thứ khách không cần. Kiểm tra thật rồi mới báo xong, việc chưa xong thì nói thẳng. Giữ phần đã làm của đồng nghiệp, bàn giao rõ ràng. Dùng công sức và chi phí vừa đủ cho việc.";

    public const int MaxRuleEdits = 3, MaxStaffEdits = 2, MaxUndo = 2, MaxPerTarget = 8, MaxHired = 5, MaxText = 300;

    public static readonly IReadOnlyDictionary<string, string> Stages = new Dictionary<string, string>
    {
        ["all"] = "Cả công ty", ["client"] = "Sở thích của khách", ["analysis"] = "Phân tích yêu cầu", ["planning"] = "Thiết kế dự án và chia việc", ["design"] = "Thiết kế giao diện",
        ["slice"] = "Cắt giao diện", ["build"] = "Lập trình", ["test"] = "Kiểm thử", ["review"] = "Review code", ["accept"] = "Duyệt và nghiệm thu nội bộ"
    };

    readonly object _lock = new();
    readonly SemaphoreSlim _editing = new(1, 1);
    HandbookState _state = Load(file);

    /// <summary>App gắn vào để sửa bảng nhân sự đang lưu: hàm nhận bản mới nhất, trả về true nếu có sửa và cần lưu.</summary>
    public Func<Func<ModelCatalog, bool>, Task>? EditStaff { get; set; }
    public event Action? Changed;

    public IReadOnlyList<Rule> Rules { get { lock (_lock) return _state.Rules.ToArray(); } }
    /// <summary>Mới nhất ở đầu.</summary>
    public IReadOnlyList<CompanyChange> Changes { get { lock (_lock) return _state.Changes.ToArray(); } }
    public IReadOnlyList<ProjectScore> Projects { get { lock (_lock) return _state.Projects.ToArray(); } }

    static HandbookState Load(string? file)
    {
        if (file == null || !File.Exists(file)) return Empty();
        try
        {
            if (JsonSerializer.Deserialize<HandbookState>(File.ReadAllText(file)) is { Rules: not null, Changes: not null, Projects: not null, Charter: not null, Posts: not null, Tracks: not null } s
                && s.Rules.All(r => r is { Id: not null, Target: not null, Text: not null, Project: not null }) && s.Changes.All(c => c is { Id: not null, Title: not null }) && s.Projects.All(p => p is { Name: not null })) return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* giữ bản hỏng ở .bak rồi mở sổ mới */ }
        try { File.Copy(file, file + ".bak", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Empty();
    }

    static HandbookState Empty() => new(1, [], [], [], DefaultCharter, [], []);

    void Update(Func<HandbookState, HandbookState> change)
    {
        lock (_lock)
        {
            _state = change(_state);
            if (file != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                AtomicJson.Write(file, _state);
            }
        }
        Changed?.Invoke();
    }

    string NewId(string prefix)
    {
        lock (_lock)
        {
            _state = _state with { Next = _state.Next + 1 };
            return prefix + (_state.Next - 1);
        }
    }

    // ---- Dùng khi giao việc ----

    /// <summary>Phần kinh nghiệm gắn vào cuối lời giao việc, rỗng nếu chưa có gì.</summary>
    /// <param name="covers">Vị trí mà người này đang làm thay, để họ thừa hưởng cả kinh nghiệm của vị trí đó.</param>
    public string For(string stage, string staff, string? model = null, string? covers = null)
    {
        bool Is(string target, string? id) => target.Equals(id, StringComparison.OrdinalIgnoreCase);
        var mine = Rules.Where(r => (r.Target is "all" or "client" || r.Target == stage || Is(r.Target, staff) || Is(r.Target, covers)) && (r.Model == null || r.Model == model)).ToList();
        var post = Posts.FirstOrDefault(p => Is(p.Staff, staff));
        return $"\n\nCÔNG TY CỦA CHÚNG TA:\n{Charter}" +
            (post is { New: true, Before: { } before } ? $"\n\nBÀN GIAO VỊ TRÍ: bạn vừa tiếp quản vị trí này từ {before}. Công ty, quy trình và cách làm không đổi; hãy làm tiếp như người cũ, theo kinh nghiệm công ty đã đúc kết dưới đây." : "") +
            (mine.Count == 0 ? "" : "\n\nKINH NGHIỆM CỦA CÔNG TY từ các dự án trước (làm theo khi phù hợp với việc này):\n" + string.Join("\n", mine.Select(r => (r.Target == "client" ? "- Khách: " : "- ") + r.Text))) +
            "\n\nYêu cầu của khách và định dạng trả lời nêu ở trên luôn được ưu tiên.";
    }

    // ---- Người giữ vị trí ----

    public string Charter { get { lock (_lock) return _state.Charter; } }
    public void SetCharter(string text) => Update(s => s with { Charter = text.Trim() is { Length: > 0 } t ? t.Length > 1500 ? t[..1500] : t : DefaultCharter });
    public IReadOnlyList<Post> Posts { get { lock (_lock) return _state.Posts.ToArray(); } }
    public IReadOnlyList<Track> Tracks { get { lock (_lock) return _state.Tracks.ToArray(); } }

    static string Named(AgentKind a, string model) => $"{CliLocator.Name(a)} {model}";

    /// <summary>Đầu mỗi dự án: xem vị trí nào đã đổi AI, dù đổi bằng cách nào. Trả về những người vừa tiếp quản.</summary>
    public List<Post> Settle(IEnumerable<(Staff Staff, Pick Pick)> staff)
    {
        var old = Posts;
        var taken = new List<Post>();
        var now = staff.Select(x =>
        {
            var model = x.Pick.Model ?? "mặc định";
            var p = old.FirstOrDefault(o => o.Staff == x.Staff.Id);
            if (p != null && p.Agent == x.Staff.Agent && p.Model == model) return p;
            var next = new Post(x.Staff.Id, x.Staff.Agent, model, DateTimeOffset.Now, p == null ? null : Named(p.Agent, p.Model), p != null);
            if (p != null) taken.Add(next);
            return next;
        }).ToList();
        now.AddRange(old.Where(p => now.All(n => n.Staff != p.Staff)));
        if (!now.SequenceEqual(old)) Update(s => s with { Posts = now });
        return taken;
    }

    /// <summary>Cuối dự án: cộng thành tích của từng người, và kết thúc giai đoạn bàn giao của ai đã làm việc.</summary>
    public void Count(IEnumerable<Job> jobs)
    {
        var done = jobs.Where(j => j.Staff != "" && j.Model != "" && j.Started != null).ToList();
        if (done.Count == 0) return;
        Update(s =>
        {
            var tracks = s.Tracks.ToList();
            foreach (var g in done.GroupBy(j => (j.Staff, j.Model)))
            {
                var i = tracks.FindIndex(t => t.Staff == g.Key.Staff && t.Model == g.Key.Model);
                var t = i >= 0 ? tracks[i] : new(g.Key.Staff, g.Key.Model, 0, 0, 0, 0);
                t = t with { Jobs = t.Jobs + g.Count(), Failed = t.Failed + g.Count(j => j.State is JobState.Failed), Minutes = t.Minutes + g.Sum(j => j.Worked.TotalMinutes), Usd = t.Usd + g.Sum(j => j.Usd ?? 0) };
                if (i >= 0) tracks[i] = t; else tracks.Add(t);
            }
            return s with { Tracks = tracks, Posts = s.Posts.Select(p => p.New && done.Any(j => j.Staff == p.Staff) ? p with { New = false } : p).ToList() };
        });
    }

    public static string Line(CompanyChange c) => $"{c.Title.TrimEnd('.')}. Lý do: {c.Why}";
    public static string Line(Track t) => FormattableString.Invariant($"{t.Model}: {t.Jobs} việc, {t.Failed} hỏng, trung bình {t.Minutes / Math.Max(1, t.Jobs):0.#} phút và ${t.Usd / Math.Max(1, t.Jobs):0.00} mỗi việc");

    /// <summary>Cả công ty trong một văn bản: ai, hoặc AI nào, đọc xong cũng tiếp quản được.</summary>
    public string ToManual(ModelCatalog catalog)
    {
        var sb = new StringBuilder($"# Sổ tay công ty\n\nCập nhật {DateTimeOffset.Now:dd/MM/yyyy HH:mm}. AI giữ từng vị trí có thể thay đổi, còn những điều dưới đây thuộc về công ty.\n\n## Bản sắc\n\n{Charter}\n\n## Quy trình\n\n");
        sb.AppendLine("1. Giám đốc tiếp nhận yêu cầu\n2. Phòng Phân tích lập hồ sơ\n3. Giám đốc thiết kế dự án\n4. **Khách duyệt hồ sơ**\n5. Các phòng phân tích, giám đốc chia việc\n6. Thiết kế giao diện, giám đốc duyệt\n7. **Khách duyệt giao diện**\n8. Cắt giao diện\n9. Lập trình\n10. Kiểm thử, review code, giám đốc nghiệm thu\n11. **Khách nghiệm thu**\n12. Bàn giao");
        var rules = Rules;
        sb.AppendLine("\n## Kinh nghiệm theo bước");
        foreach (var (key, name) in Stages)
            if (rules.Where(r => r.Target == key).ToList() is { Count: > 0 } some) sb.AppendLine($"\n### {name}\n\n{string.Join("\n", some.Select(Write))}");
        sb.AppendLine("\n## Vị trí");
        foreach (var s in catalog.Staff)
        {
            sb.AppendLine($"\n### {s.Title} (`{s.Id}`)\n\n{s.Dept}. {s.Duties}.\n\n- Đang giữ: {Named(s.Agent, s.Pick.ToString())}\n- Làm thay: {(s.Backup.Length == 0 ? "không ai" : string.Join(", ", s.Backup.Select(b => catalog.Find(b)?.Title ?? b)))}");
            foreach (var t in Tracks.Where(t => t.Staff == s.Id)) sb.AppendLine("- Thành tích " + Line(t));
            foreach (var r in rules.Where(r => r.Target == s.Id)) sb.AppendLine(Write(r));
        }
        sb.AppendLine("\n## Công ty đã tự thay đổi\n");
        foreach (var c in Changes) sb.AppendLine($"- {c.At:dd/MM/yyyy}{(c.Undone ? " (đã hoàn tác)" : "")}: {Line(c)}");
        sb.AppendLine("\n## Kết quả các dự án\n");
        foreach (var p in Projects) sb.AppendLine($"- {p.Name}: {Line(p)}");
        return sb.ToString();

        static string Write(Rule r) => $"- {r.Text}{(r.Model == null ? "" : $" (riêng cho {r.Model})")}";
    }

    public int Active => Changes.Count(c => !c.Undone);

    public void Record(ProjectScore score) => Update(s => s with { Projects = [score, .. s.Projects.Take(99)] });

    // ---- Người dùng tự sửa ----

    public string? AddRule(string target, string text)
    {
        if (Clean(text) is not { } ok) return "Quy tắc cần từ 10 tới 300 ký tự, không chứa đường dẫn hay địa chỉ web, và không bỏ bước duyệt hay kiểm tra.";
        if (Rules.Count(r => r.Target == target) >= MaxPerTarget) return $"Mỗi nhóm tối đa {MaxPerTarget} quy tắc. Hãy bỏ bớt quy tắc cũ trước.";
        var rule = new Rule(NewId("Q"), target, ok, "", "", DateTimeOffset.Now);
        Update(s => s with { Rules = [.. s.Rules, rule] });
        return null;
    }

    public void RemoveRule(string id) => Update(s => s with { Rules = s.Rules.Where(r => r.Id != id).ToList() });

    // ---- Công ty tự sửa ----

    [GeneratedRegex(@"\b(claude|opus|sonnet|haiku|fable|chatgpt|codex|gpt|gemini|antigravity|anthropic|openai|google)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Vendor();
    [GeneratedRegex(@"https?:|www\.|[A-Za-z]:[\\/]|\\\\|(bỏ|bỏ qua|không cần|khỏi|đừng|không)\s+(\S+\s+){0,3}(duyệt|kiểm thử|review|nghiệm thu|kiểm định|hỏi khách|test)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Forbidden();

    /// <summary>Quy tắc sống qua mọi dự án sau, nên không nhận đường dẫn, địa chỉ web hay lời khuyên bỏ bước kiểm tra.</summary>
    static string? Clean(string text)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length is >= 10 and <= MaxText && !Forbidden().IsMatch(text) ? text : null;
    }

    /// <summary>Áp dụng đề xuất sau một dự án. Trả về những thay đổi đã làm; mục nào phạm giới hạn thì bỏ và ghi lý do vào skipped.</summary>
    public async Task<List<CompanyChange>> ApplyAsync(string project, Improvement plan, List<string> skipped)
    {
        await _editing.WaitAsync();
        try
        {
            var made = new List<CompanyChange>();
            foreach (var id in plan.Undo.Take(MaxUndo))
                if (await UndoLockedAsync(id) is { } problem) skipped.Add($"Hoàn tác {id}: {problem}");
                else if (Changes.First(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is var old) made.Add(old with { Title = "Rút lại: " + old.Title, Why = "chưa thấy có ích ở các dự án sau" });

            List<string> staff = [];
            if (EditStaff != null)
            {
                var hired = new List<CompanyChange>();
                await EditStaff(catalog =>
                {
                    foreach (var e in plan.Staff.Take(MaxStaffEdits)) if (Take(e.Id == "" ? e.Title : e.Id, Staffing(catalog, e, project)) is { } c) hired.Add(c);
                    staff = catalog.Staff.Select(s => s.Id).ToList();
                    return hired.Count > 0;
                });
                // Chỉ ghi nhật ký khi bảng nhân sự đã lưu xong.
                hired.ForEach(Log);
            }
            foreach (var e in plan.Rules.Take(MaxRuleEdits)) if (Take(e.Id == "" ? e.Text : e.Id, Ruling(e, project, staff)) is { } c) Log(c);
            return made;

            CompanyChange? Take(string name, (CompanyChange? Change, string Problem) x)
            {
                if (x.Change == null) skipped.Add($"{name}: {x.Problem}");
                return x.Change;
            }
            void Log(CompanyChange change)
            {
                made.Add(change);
                Update(s => s with
                {
                    Changes = [change, .. s.Changes.Take(199)],
                    Rules = change.RuleAfter is { } after ? change.RuleBefore == null ? [.. s.Rules, after] : s.Rules.Select(r => r.Id == after.Id ? after : r).ToList()
                        : change.RuleBefore is { } gone ? s.Rules.Where(r => r.Id != gone.Id).ToList() : s.Rules
                });
            }
        }
        finally { _editing.Release(); }
    }

    (CompanyChange?, string) Ruling(RuleEdit e, string project, List<string> staff)
    {
        if (e.Why == "") return (null, "không nêu bằng chứng");
        var old = Rules.FirstOrDefault(r => r.Id.Equals(e.Id, StringComparison.OrdinalIgnoreCase));
        if (e.Kind != EditKind.Add)
        {
            if (old == null) return (null, "không có quy tắc này");
            if (old.Project == "") return (null, "quy tắc do khách tự viết");
        }
        CompanyChange Made(string title, Rule? before, Rule? after) => new(NewId("C"), DateTimeOffset.Now, project, title, e.Why, before, after);
        if (e.Kind == EditKind.Remove) return (Made("Bỏ quy tắc: " + old!.Text, old, null), "");
        if (Clean(e.Text) is not { } text) return (null, "nội dung không hợp lệ hoặc bỏ bước kiểm tra");
        var model = e.Model != "" ? e.Model.Split(' ')[0] : e.Kind == EditKind.Edit ? old!.Model : null;
        if (model == null && Vendor().IsMatch(text)) return (null, "kinh nghiệm chung không được gắn với một AI, vì vị trí có thể đổi AI");
        if (Rules.Any(r => r.Id != old?.Id && r.Text.Equals(text, StringComparison.OrdinalIgnoreCase))) return (null, "đã có quy tắc này");
        if (e.Kind == EditKind.Edit) return (Made("Sửa quy tắc: " + text, old, old! with { Text = text, Why = e.Why, Project = project, At = DateTimeOffset.Now, Model = model }), "");
        var target = Stages.Keys.Concat(staff).FirstOrDefault(k => k.Equals(e.Target, StringComparison.OrdinalIgnoreCase));
        if (target == null) return (null, "không rõ áp dụng cho ai");
        if (Rules.Count(r => r.Target == target) >= MaxPerTarget) return (null, $"nhóm này đã đủ {MaxPerTarget} quy tắc");
        return (Made("Quy tắc mới: " + text, null, new(NewId("Q"), target, text, e.Why, project, DateTimeOffset.Now, model)), "");
    }

    static readonly string[] Efforts = ["low", "medium", "high"];

    (CompanyChange?, string) Staffing(ModelCatalog c, StaffEdit e, string project)
    {
        if (e.Why == "") return (null, "không nêu bằng chứng");
        CompanyChange Made(string title, Staff? before, Staff? after) => new(NewId("C"), DateTimeOffset.Now, project, title, e.Why, null, null, before, after);
        var old = c.Find(e.Id);
        var fixedIds = ModelCatalog.Default().Staff.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (e.Kind == EditKind.Remove)
        {
            if (old == null) return (null, "không có nhân viên này");
            // Quy trình gọi các chức vụ gốc theo Id nên không bỏ được.
            if (fixedIds.Contains(old.Id) || old == c.Staff[0]) return (null, "chức vụ gốc của quy trình");
            c.Staff.Remove(old);
            return (Made($"Cho nghỉ việc: {old.Title}", old, null), "");
        }
        var basis = e.Kind == EditKind.Add ? c.Find(e.Like) : old;
        if (basis == null) return (null, e.Kind == EditKind.Add ? "không rõ tuyển theo mẫu ai" : "không có nhân viên này");
        if (e.Kind == EditKind.Add)
        {
            if (!Regex.IsMatch(e.Id, "^[a-z][a-z0-9_]{2,23}$") || old != null || Stages.ContainsKey(e.Id)) return (null, "Id trùng hoặc không hợp lệ");
            if (basis == c.Staff[0]) return (null, "chỉ có một giám đốc");
            if (c.Staff.Count(s => !fixedIds.Contains(s.Id)) >= MaxHired) return (null, $"đã tuyển thêm đủ {MaxHired} người");
            if (e.Title is not { Length: > 0 and <= 40 } || e.Duties == "") return (null, "thiếu chức danh hoặc nhiệm vụ");
        }
        var agent = e.Agent ?? basis.Agent;
        var to = basis with
        {
            Agent = agent, Model = e.Model == "" ? basis.Model : e.Model, Effort = e.Effort == "" ? basis.Effort : e.Effort,
            Duties = e.Duties == "" ? basis.Duties : e.Duties.ReplaceLineEndings(" ").Trim(),
            Backup = e.Backup == null ? basis.Backup : [.. e.Backup.Select(b => c.Find(b)?.Id).OfType<string>().Where(b => b != basis.Id && b != c.Staff[0].Id).Distinct()]
        };
        if (e.Kind == EditKind.Add) to = to with { Id = e.Id, Title = e.Title.Trim(), Backup = to.Backup.Length > 0 ? to.Backup : [basis.Id] };
        if (Same(basis, to)) return (null, "không có gì thay đổi");
        if (to.Duties.Length > MaxText || Forbidden().IsMatch(to.Duties)) return (null, "nhiệm vụ không hợp lệ");
        if (basis.Backup.Length > 0 && to.Backup.Length == 0) return (null, "phải còn người làm thay");
        if (basis == c.Staff[0] && to.Pick != basis.Pick || basis == c.Staff[0] && to.Agent != basis.Agent) return (null, "model của giám đốc do khách chọn");
        if (basis.Id == "artist" && to.Agent != basis.Agent) return (null, "chỉ ChatGPT tạo được ảnh");
        if (to.Pick != basis.Pick || to.Agent != basis.Agent)
        {
            double? Price(AgentKind a, string m) => c.Models.FirstOrDefault(x => x.Agent == a && x.Id == m)?.Output;
            if (!Efforts.Contains(to.Effort) || Price(to.Agent, to.Model) is not { } price || c.Usable(to.Agent, to.Pick).Model == null) return (null, "model hoặc mức suy luận không dùng được");
            if (to.Model != basis.Model && price > 10 && price > 2 * (Price(basis.Agent, basis.Model) ?? 0)) return (null, "model đắt hơn quá nhiều");
        }
        if (e.Kind == EditKind.Add) c.Staff.Add(to); else c.Staff[c.Staff.IndexOf(basis)] = to;
        return (Made(e.Kind == EditKind.Add ? $"Tuyển thêm: {to.Title} ({to.Pick})" : $"{to.Title}: {Difference(basis, to, c)}", e.Kind == EditKind.Add ? null : basis, to), "");
    }

    static string Difference(Staff a, Staff b, ModelCatalog c) => string.Join("; ", new[]
    {
        a.Pick != b.Pick || a.Agent != b.Agent ? $"đổi từ {a.Pick} sang {b.Pick}" : "",
        a.Duties != b.Duties ? "nhiệm vụ mới: " + b.Duties : "",
        a.Backup.SequenceEqual(b.Backup) ? "" : "người làm thay: " + string.Join(", ", b.Backup.Select(x => c.Find(x)?.Title ?? x))
    }.Where(x => x != ""));

    static bool Same(Staff? a, Staff? b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);

    /// <summary>Trả lại như trước một thay đổi. Trả về lý do nếu không làm được.</summary>
    public async Task<string?> UndoAsync(string id)
    {
        await _editing.WaitAsync();
        try { return await UndoLockedAsync(id); }
        finally { _editing.Release(); }
    }

    async Task<string?> UndoLockedAsync(string id)
    {
        if (Changes.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { Undone: false } x) return "không có thay đổi này, hoặc đã hoàn tác rồi";
        const string moved = "chỗ này đã được sửa tiếp sau đó";
        if (x.StaffBefore != null || x.StaffAfter != null)
        {
            if (EditStaff == null) return "không mở được bảng nhân sự";
            var problem = moved;
            await EditStaff(c =>
            {
                var now = c.Find((x.StaffAfter ?? x.StaffBefore)!.Id);
                if (!Same(now, x.StaffAfter)) return false;
                if (x.StaffBefore == null) c.Staff.Remove(now!);
                else if (now == null) c.Staff.Add(x.StaffBefore);
                else c.Staff[c.Staff.IndexOf(now)] = x.StaffBefore;
                problem = null;
                return true;
            });
            if (problem != null) return problem;
        }
        else if (Rules.FirstOrDefault(r => r.Id == (x.RuleAfter ?? x.RuleBefore)?.Id) != x.RuleAfter) return moved;
        Update(s => s with
        {
            Changes = s.Changes.Select(c => c.Id == x.Id ? c with { Undone = true } : c).ToList(),
            Rules = x.RuleAfter is { } after ? x.RuleBefore is { } before ? s.Rules.Select(r => r.Id == after.Id ? before : r).ToList() : s.Rules.Where(r => r.Id != after.Id).ToList()
                : x.RuleBefore is { } gone ? [.. s.Rules, gone] : s.Rules
        });
        return null;
    }

    // ---- Cho cuộc họp rút kinh nghiệm ----

    public string ToText()
    {
        var sb = new StringBuilder("QUY TẮC ĐANG ÁP DỤNG:\n");
        var rules = Rules;
        if (rules.Count == 0) sb.AppendLine("(chưa có)");
        foreach (var r in rules) sb.AppendLine($"- {r.Id} [{r.Target}]{(r.Project == "" ? " (khách viết, không được sửa)" : "")}{(r.Model == null ? "" : $" (chỉ khi dùng {r.Model})")}: {r.Text}");
        sb.AppendLine("\nTHAY ĐỔI GẦN ĐÂY (mới nhất trước):");
        var changes = Changes.Take(12).ToList();
        if (changes.Count == 0) sb.AppendLine("(chưa có)");
        foreach (var c in changes) sb.AppendLine($"- {c.Id}, {c.At:dd/MM HH:mm}{(c.Undone ? ", đã hoàn tác" : "")}: {Line(c)}");
        sb.AppendLine("\nTHÀNH TÍCH THEO VỊ TRÍ VÀ MODEL (cộng dồn):");
        foreach (var t in Tracks.TakeLast(40)) sb.AppendLine($"- {t.Staff}, {Line(t)}");
        sb.AppendLine("\nKẾT QUẢ CÁC DỰ ÁN GẦN ĐÂY (mới nhất trước):");
        var projects = Projects.Take(8).ToList();
        if (projects.Count == 0) sb.AppendLine("(đây là dự án đầu tiên)");
        foreach (var p in projects) sb.AppendLine("- " + Line(p));
        return sb.ToString();
    }

    public static string Line(ProjectScore p) => FormattableString.Invariant($"{p.At:dd/MM HH:mm}, mức {TeamRunner.LevelName(p.Level)}, {Result(p.Outcome)}, {p.FixRounds} vòng sửa, khách góp ý {p.Feedbacks} lần, kiểm thử đạt {p.TestsOk}/{p.Tests}, {p.FailedJobs} việc hỏng, {p.Handovers} lần làm thay, {p.Work.TotalMinutes:0} phút công") +
        (p.Usd is { } usd ? FormattableString.Invariant($", ${usd:0.00}") : "") + $", {p.Changes} thay đổi đang áp dụng";

    public static string Result(Outcome o) => o switch { Outcome.Approved => "đạt", Outcome.NotReviewed => "xong nhưng chưa được review", Outcome.NotApproved => "chưa đạt", _ => "thất bại" };
}

public partial class TeamRunner
{
    /// <summary>Null nếu câu trả lời không đúng định dạng. Không có gì cần sửa thì các danh sách rỗng.</summary>
    public static Improvement? ParseImprovement(string text)
    {
        if (FindJson(text) is not { } j || Text(j, "summary") == "") return null;
        static EditKind? Kind(JsonElement e) => Text(e, "op").ToLowerInvariant() switch { "add" or "hire" => EditKind.Add, "edit" => EditKind.Edit, "remove" or "retire" => EditKind.Remove, _ => null };
        return new(Text(j, "summary"),
            Items(j, "rules").Where(r => Kind(r) != null).Select(r => new RuleEdit(Kind(r)!.Value, Text(r, "id"), Text(r, "target"), Text(r, "text"), Text(r, "why"), Text(r, "model"))).ToList(),
            Items(j, "staff").Where(s => Kind(s) != null).Select(s => new StaffEdit(Kind(s)!.Value, Text(s, "id"), Text(s, "like"), Text(s, "title"),
                Enum.TryParse<AgentKind>(Text(s, "agent"), true, out var a) && Enum.IsDefined(a) ? a : null, Text(s, "model"), Text(s, "effort").ToLowerInvariant(), Text(s, "duties"),
                Strings(s, "backup") is { Count: > 0 } b ? [.. b] : null, Text(s, "why"))).ToList(),
            Strings(j, "undo"));
    }
}
