using System.Text;
using System.Text.Json;

namespace AiTeam.Core;

public record WorkItem(string Staff, string Title, string Brief, bool ReadOnly);

/// <summary>Bản phân công của giám đốc. Tasks rỗng và Answer có nội dung nghĩa là giám đốc trả lời luôn.</summary>
public record WorkPlan(Level Level, string Summary, List<WorkItem> Tasks, List<string> Reviewers, string? Answer);

public record Verdict(bool Approve, string Reason, string? Staff, string? Brief);

public partial class TeamRunner
{
    const int MaxTasks = 6;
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

    static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : [];

    public static WorkPlan? ParsePlan(string text)
    {
        if (FindJson(text) is not { } j) return null;
        var level = Text(j, "level").ToLowerInvariant() switch { "easy" => Level.Easy, "hard" => Level.Hard, _ => Level.Medium };
        var tasks = Items(j, "tasks").Where(t => Text(t, "brief") != "").Take(MaxTasks)
            .Select(t => new WorkItem(Text(t, "staff"), Text(t, "title"), Text(t, "brief"),
                t.TryGetProperty("readOnly", out var ro) && ro.ValueKind == JsonValueKind.True)).ToList();
        var reviewers = Items(j, "reviewers").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
        var answer = Text(j, "answer");
        if (tasks.Count == 0 && answer == "") return null;
        return new(level, Text(j, "summary"), tasks, reviewers, answer == "" ? null : answer);
    }

    public static Verdict? ParseVerdict(string text)
    {
        if (FindJson(text) is not { } j) return null;
        return Text(j, "decision").ToLowerInvariant() switch
        {
            "approve" => new(true, Text(j, "reason"), null, null),
            "fix" => new(false, Text(j, "reason"), Text(j, "staff"), Text(j, "brief")),
            _ => null
        };
    }

    static Pick PickFor(Staff s, TeamOptions o) =>
        o.Models.TryGetValue(s.Agent, out var forced) && !string.IsNullOrWhiteSpace(forced) ? new(forced, null) : o.Catalog!.Usable(s.Agent, s.Pick);

    static string Cut(string t, int max) => t.Length <= max ? t : t[..max] + "\n[đã cắt bớt]";

    /// <summary>Người được giao, rồi tới những người làm thay, bỏ ai không có mặt.</summary>
    static List<Staff> Chain(Staff first, TeamOptions o) =>
        new[] { first }.Concat(first.Backup.Select(o.Catalog!.Find).OfType<Staff>()).Where(s => o.Available.Contains(s.Agent)).ToList();

    async Task<(Staff Staff, Answer Answer)?> AssignAsync(string step, IEnumerable<Staff> chain, string prompt, Workspace ws, Access access,
        TeamOptions o, CancellationToken ct)
    {
        foreach (var s in chain)
        {
            var pick = PickFor(s, o);
            onStage(step, $"{s.Title}: {Who(s.Agent, pick)}");
            var r = await Call($"{step} ({s.Title})", s.Agent, pick, prompt, ws, access, o, ct);
            if (r.Result.Ok) return (s, r);
            onStage($"{s.Title} ({CliLocator.Name(s.Agent)}) không làm được, tìm người thay", r.Result.Error ?? "");
        }
        return null;
    }

    static string Roster(TeamOptions o)
    {
        var sb = new StringBuilder();
        foreach (var s in o.Catalog!.Staff.Skip(1).Where(s => o.Available.Contains(s.Agent)))
        {
            var price = o.Catalog.Models.FirstOrDefault(m => m.Agent == s.Agent && m.Id == s.Model);
            sb.AppendLine($"- {s.Id}: {s.Title}, hãng {s.Agent}, model {s.Model} ({s.Effort})" +
                (price == null ? "" : FormattableString.Invariant($", giá ${price.Input}/${price.Output}")) +
                $". {s.Duties}." + (s.CanWrite ? "" : " [chỉ đọc]") + (s.CanReview ? " [review được]" : ""));
        }
        return sb.ToString();
    }

    static string PlanPrompt(string task, TeamOptions o) =>
        "Bạn là Giám đốc dự án của một công ty phần mềm nhỏ. Nhân viên là các model AI khác nhau. " +
        "Hãy nghiên cứu project trong thư mục hiện tại, rồi phân công việc dưới đây cho đúng người. Bạn không tự sửa file.\n\n" +
        $"NHÂN SỰ (giá là USD cho 1 triệu token vào/ra):\n{Roster(o)}\n" +
        "NGUYÊN TẮC:\n" +
        "- Chọn người rẻ nhất mà vẫn làm tốt việc đó. Tính cả chi phí làm lại nếu họ làm hỏng.\n" +
        "- Ít đầu việc nhất có thể. Mỗi đầu việc tốn thêm một lần đọc lại project, nên việc nhỏ chỉ cần một người làm trọn. " +
        $"Chỉ chia khi các phần cần thế mạnh khác nhau. Tối đa {MaxTasks} đầu việc.\n" +
        "- Bạn đã đọc code thì đừng thuê người nghiên cứu đọc lại. Chỉ giao nghiên cứu khi cần đọc rất nhiều file.\n" +
        "- Các việc sửa file chạy lần lượt theo thứ tự bạn ghi, trên cùng một thư mục. Các việc chỉ đọc đứng liền nhau chạy song song.\n" +
        "- brief phải đủ để người nhận làm ngay: file nào, làm gì, tiêu chí đạt, cách kiểm tra. Họ không thấy những gì bạn vừa đọc.\n" +
        "- Người review phải khác hãng với người viết. easy và medium: một người. hard: tối đa hai người.\n" +
        "- level: easy là sửa nhỏ rõ ràng; medium là tính năng hay lỗi thông thường; hard là nhiều phần liên quan, " +
        "hoặc đụng tới bảo mật, thanh toán, dữ liệu có thể mất, chạy song song, phần cứng.\n" +
        "- Nếu đây chỉ là câu hỏi, không cần sửa file, thì để tasks rỗng và trả lời đầy đủ trong answer.\n\n" +
        $"VIỆC CẦN LÀM:\n{task}\n\n" +
        "Trả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" +
        """{"level":"easy|medium|hard","summary":"nhận định và lý do phân công, 1-3 câu","tasks":[{"staff":"id","title":"tên việc","brief":"hướng dẫn","readOnly":false}],"reviewers":["id"],"answer":""}""";

    static WorkPlan DefaultPlan(string task) => new(Level.Medium, "Không đọc được bản phân công nên dùng cách chia mặc định.",
        [new("dev", "Thực hiện yêu cầu", task, false)], ["qa"], null);

    async Task<TeamResult> CompanyAsync(string task, Workspace ws, TeamOptions o, CancellationToken ct)
    {
        var catalog = o.Catalog!;
        var before = await ws.DiffAsync();
        var led = await AssignAsync("Giám đốc nghiên cứu và phân công", Chain(catalog.Staff[0], o), PlanPrompt(task, o), ws, Access.ReadOnly, o, ct);
        if (led == null) return new(Outcome.Failed, "Không ai nhận vai giám đốc được.");
        await WarnIfChanged(ws, before);
        var (director, directorAnswer) = led.Value;
        var plan = ParsePlan(directorAnswer.Result.Text) ?? DefaultPlan(task);
        if (plan.Tasks.Count == 0)
        {
            onStage($"{CliLocator.Name(director.Agent)} trả lời", plan.Answer!);
            return new(Outcome.Answered, "Giám đốc đã trả lời.");
        }

        // Tên lạ, hoặc giao việc sửa file cho người chỉ đọc, thì chuyển về kỹ sư phần mềm.
        var fallback = catalog.Find("dev") ?? catalog.Staff.Skip(1).First(s => s.CanWrite);
        var work = plan.Tasks.Select(t =>
        {
            var s = catalog.Find(t.Staff);
            if (s == null || s == catalog.Staff[0]) s = fallback;
            return (Item: t with { ReadOnly = t.ReadOnly || !s.CanWrite }, Staff: s);
        }).ToList();
        onStage($"Bảng phân công, mức {LevelName(plan.Level)}", plan.Summary + "\n\n" +
            string.Join("\n", work.Select((w, i) => $"{i + 1}. {w.Item.Title}: {w.Staff.Title} ({PickFor(w.Staff, o)}){(w.Item.ReadOnly ? ", chỉ đọc" : "")}")) +
            $"\nReview: {string.Join(", ", plan.Reviewers.Select(id => catalog.Find(id)?.Title ?? id))}");

        var reports = new List<string>();
        var writers = new List<Staff>();
        Answer? last = null;

        string StaffPrompt(Staff s, WorkItem t) =>
            $"Bạn là {s.Title} trong một công ty phần mềm nhỏ. Giám đốc giao cho bạn một phần việc. Làm trong thư mục hiện tại.\n" +
            (t.ReadOnly ? "Chỉ đọc, không sửa file.\n"
                : "Chỉ làm phần được giao. Giữ nguyên thay đổi của đồng nghiệp. Chạy build/test phù hợp nếu có. Không commit, không push.\n") +
            $"Cuối cùng báo ngắn: đã làm gì, đã kiểm tra gì, còn gì chưa xong.\n\nYÊU CẦU CHUNG CỦA KHÁCH:\n{task}\n\n" +
            $"PHẦN VIỆC CỦA BẠN: {t.Title}\n{t.Brief}" +
            (reports.Count == 0 ? "" : "\n\nBÁO CÁO CỦA ĐỒNG NGHIỆP:\n" + string.Join("\n\n", reports)) + $"\n\n{Vi}";

        for (var i = 0; i < work.Count;)
        {
            var batch = work[i].Item.ReadOnly ? work.Skip(i).TakeWhile(w => w.Item.ReadOnly).ToList() : [work[i]];
            i += batch.Count;
            before = await ws.DiffAsync();
            var done = await Task.WhenAll(batch.Select(async w => (w.Item, Done: await AssignAsync(w.Item.Title,
                Chain(w.Staff, o).Where(s => w.Item.ReadOnly || s.CanWrite), StaffPrompt(w.Staff, w.Item), ws,
                w.Item.ReadOnly ? Access.ReadOnly : Access.Write, o, ct))));
            if (batch[0].Item.ReadOnly) await WarnIfChanged(ws, before);
            foreach (var (item, d) in done)
            {
                if (d is not { } x)
                {
                    // Nghiên cứu thiếu thì vẫn làm tiếp được, còn thiếu phần code thì dừng.
                    if (!item.ReadOnly) return new(Outcome.Failed, $"Không ai làm được việc \"{item.Title}\".");
                    continue;
                }
                onStage($"Báo cáo của {x.Staff.Title} ({CliLocator.Name(x.Staff.Agent)})", x.Answer.Result.Text);
                reports.Add($"### {x.Staff.Title}: {item.Title}\n{Cut(x.Answer.Result.Text, MaxReportChars)}");
                if (!item.ReadOnly) { writers.Add(x.Staff); last = x.Answer; }
            }
        }
        if (last == null) return new(Outcome.Answered, "Đã xong phần nghiên cứu, không có việc sửa file.");

        for (var round = 0; ; round++)
        {
            var diff = await ws.DiffAsync();
            if (ws.Isolated && diff.Length == 0) return new(Outcome.Failed, "Nhân viên không tạo ra thay đổi nào.");
            var shown = ws.Isolated ? Cut(Workspace.SummarizeBinaryDiff(diff), MaxDiffChars) : "(project không có git, hãy đọc trực tiếp các file nêu trong báo cáo)";
            var reviews = await ReviewAsync($"Review lần {round + 1}", task, plan, writers, reports, shown, ws, o, ct);
            foreach (var (s, a) in reviews) onStage($"Review của {s.Title} ({CliLocator.Name(s.Agent)})", a.Result.Text);
            var failed = reviews.Where(x => !IsApproved(x.Answer.Result.Text)).ToList();
            var names = string.Join(", ", reviews.Select(x => x.Staff.Title));

            // Việc dễ mà review đạt thì khỏi cần giám đốc xem lại.
            if (plan.Level == Level.Easy && reviews.Count > 0 && failed.Count == 0) return new(Outcome.Approved, $"Đã review đạt ({names}).");

            var opinions = reviews.Count == 0 ? "(không có ai review được)"
                : string.Join("\n\n", reviews.Select(x => $"### {x.Staff.Title}\n{Cut(x.Answer.Result.Text, MaxReportChars)}"));
            var verdict = await JudgeAsync(director, directorAnswer, task, reports, opinions, shown, ws, o, ct);
            if (verdict is { } v)
            {
                directorAnswer = v.Answer;
                onStage(v.Verdict.Approve ? "Giám đốc nghiệm thu" : "Giám đốc yêu cầu sửa", v.Verdict.Reason);
                if (v.Verdict.Approve)
                    return reviews.Count == 0 ? new(Outcome.NotReviewed, "Giám đốc đồng ý, nhưng không có nhân viên nào review được.")
                        : new(Outcome.Approved, failed.Count == 0 ? $"Review đạt ({names}), giám đốc đã nghiệm thu."
                            : $"Giám đốc đã nghiệm thu, dù {string.Join(", ", failed.Select(x => x.Staff.Title))} còn góp ý.");
            }
            else if (failed.Count == 0)
                return reviews.Count == 0 ? new(Outcome.NotReviewed, "Code đã viết nhưng không ai review được.")
                    : new(Outcome.Approved, $"Đã review đạt ({names}), giám đốc chưa xem lại được.");

            if (round >= o.MaxFixRounds) return new(Outcome.NotApproved, "Đã hết số vòng sửa mà vẫn còn góp ý.",
                NextBrief: verdict?.Verdict.Brief);

            var fixer = catalog.Find(verdict?.Verdict.Staff) is { CanWrite: true } chosen ? chosen
                : catalog.Find(writers[^1].EscalateTo) ?? writers[^1];
            // Cùng người, cùng model thì tiếp tục phiên cũ để tận dụng cache; khác thì mở phiên mới kèm đủ bối cảnh.
            var same = fixer.Agent == last.Agent && PickFor(fixer, o) == last.Pick && last.Result.SessionId != null;
            var brief = (verdict?.Verdict.Brief is { Length: > 0 } b ? $"CHỈ ĐẠO CỦA GIÁM ĐỐC:\n{b}\n\n" : "") + $"REVIEW:\n{opinions}";
            var step = $"Sửa lần {round + 1}";
            (Staff Staff, Answer Answer)? fix = null;
            if (same)
            {
                onStage(step, $"{fixer.Title}: {Who(fixer.Agent, last.Pick)}, tiếp tục phiên cũ");
                var a = await Call($"{step} ({fixer.Title})", fixer.Agent, last.Pick,
                    $"Code chưa đạt. Kiểm tra từng góp ý và sửa những lỗi đúng; góp ý nào sai thì giải thích. Chạy lại kiểm tra. Không commit.\n\n{brief}\n\n{Vi}",
                    ws, Access.Write, o, ct, last.Result.SessionId);
                if (a.Result.Ok) fix = (fixer, a);
                else onStage($"{fixer.Title} không làm được, tìm người thay", a.Result.Error ?? "");
            }
            fix ??= await AssignAsync(step, Chain(fixer, o).Where(s => s.CanWrite && !(same && s == fixer)),
                StaffPrompt(fixer, new WorkItem(fixer.Id, "Sửa code đang có sẵn (chưa commit) trong thư mục theo góp ý",
                    "Kiểm tra từng góp ý và sửa những lỗi đúng; góp ý nào sai thì giải thích.\n\n" + brief, false)), ws, Access.Write, o, ct);
            if (fix is not { } f) return new(Outcome.NotApproved, "Chưa sửa xong góp ý review.");
            last = f.Answer;
            writers.Add(f.Staff);
            reports.Add($"### {f.Staff.Title}: sửa lần {round + 1}\n{Cut(last.Result.Text, MaxReportChars)}");
            onStage($"Báo cáo của {f.Staff.Title} ({CliLocator.Name(f.Staff.Agent)})", last.Result.Text);
        }
    }

    async Task<List<(Staff Staff, Answer Answer)>> ReviewAsync(string step, string task, WorkPlan plan, List<Staff> writers, List<string> reports,
        string diff, Workspace ws, TeamOptions o, CancellationToken ct)
    {
        var catalog = o.Catalog!;
        var able = plan.Reviewers.Select(catalog.Find).OfType<Staff>()
            .Concat(new[] { plan.Level == Level.Hard ? "qa_lead" : "qa", "dev2", "dev" }.Select(catalog.Find).OfType<Staff>())
            .Concat(catalog.Staff).Where(s => s.CanReview && o.Available.Contains(s.Agent)).Distinct().ToList();
        // Tốt nhất là khác hãng với mọi người viết; nếu không còn ai thì ít nhất khác hãng với người sửa sau cùng.
        var pool = able.Where(s => writers.All(w => w.Agent != s.Agent)).ToList();
        if (pool.Count == 0) pool = able.Where(s => s.Agent != writers[^1].Agent).ToList();
        pool = pool.DistinctBy(s => s.Agent).ToList();
        var want = plan.Level == Level.Hard ? Math.Clamp(plan.Reviewers.Count, 1, 2) : 1;

        var prompt = "Review thay đổi của đồng nghiệp. Đọc file liên quan để chắc chắn. Chỉ nêu lỗi thật ảnh hưởng tới kết quả, " +
            "kèm file và dòng; không bắt lỗi vụn vặt. Không sửa file.\n" +
            $"Dòng cuối cùng phải đúng một trong hai: \"{Pass}\" hoặc \"{Fix}\".\n\n" +
            $"YÊU CẦU CỦA KHÁCH:\n{task}\n\nBÁO CÁO CỦA NGƯỜI LÀM:\n{string.Join("\n\n", reports)}\n\nDIFF:\n{diff}\n\n{Vi}";
        var before = await ws.DiffAsync();
        var first = await Task.WhenAll(pool.Take(want).Select(s => AssignAsync(step, [s], prompt, ws, Access.ReadOnly, o, ct)));
        var ok = first.Where(x => x != null).Select(x => x!.Value).ToList();
        if (ok.Count == 0 && await AssignAsync(step, pool.Skip(want), prompt, ws, Access.ReadOnly, o, ct) is { } extra) ok.Add(extra);
        await WarnIfChanged(ws, before);
        return ok;
    }

    async Task<(Verdict Verdict, Answer Answer)?> JudgeAsync(Staff director, Answer earlier, string task, List<string> reports, string opinions,
        string diff, Workspace ws, TeamOptions o, CancellationToken ct)
    {
        onStage("Giám đốc xem xét", Who(earlier.Agent, earlier.Pick));
        var a = await Call($"Nghiệm thu ({director.Title})", earlier.Agent, earlier.Pick,
            "Nhân viên đã làm xong. Với tư cách giám đốc dự án, hãy quyết định nghiệm thu hay yêu cầu sửa. " +
            "Đối chiếu với yêu cầu của khách; tự kiểm tra góp ý của người review, bỏ qua góp ý sai hoặc vụn vặt. Bạn không tự sửa file.\n" +
            "Nếu cần sửa, chọn người rẻ nhất sửa được. Người cũ sửa tiếp thì rẻ vì còn nhớ việc; việc vượt sức họ thì giao cho người giỏi hơn.\n\n" +
            $"YÊU CẦU CỦA KHÁCH:\n{task}\n\nBÁO CÁO:\n{string.Join("\n\n", reports)}\n\nREVIEW:\n{opinions}\n\nDIFF:\n{Cut(diff, 20000)}\n\n" +
            "Trả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" +
            """{"decision":"approve|fix","reason":"lý do ngắn","staff":"id người sửa, nếu fix","brief":"cần sửa gì, nếu fix"}""",
            ws, Access.ReadOnly, o, ct, earlier.Result.SessionId);
        if (a.Result.Ok && ParseVerdict(a.Result.Text) is { } v) return (v, a);
        onStage("Giám đốc không đưa ra được quyết định", a.Result.Error ?? "Câu trả lời không đúng định dạng.");
        return null;
    }
}
