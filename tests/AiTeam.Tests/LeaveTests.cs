using AiTeam.Core;
using Xunit;

/// <summary>AI hết hạn mức thì nghỉ, người khác nhận bàn giao, hết giờ nghỉ thì đi làm lại.</summary>
[Collection("Git offline")]
public class LeaveTests : IDisposable
{
    static readonly DateTimeOffset Noon = new(2026, 12, 30, 12, 0, 0, TimeSpan.FromHours(7));
    readonly string _root = Directory.CreateTempSubdirectory("aiteam-leave-").FullName;
    readonly List<CompanyBoard> _boards = [];
    readonly List<(string Title, string Text)> _said = [];
    readonly List<(AgentKind Agent, AgentRequest Request)> _calls = [];
    DateTimeOffset _now = Noon;

    LeaveBook Book(string? file = null) => new(file)
    {
        Now = () => _now, Sleep = async (t, ct) => { lock (_root) _now += t; await Task.Delay(1, ct); }
    };

    sealed class Fake(LeaveTests test, Func<AgentKind, AgentRequest, AgentResult> f) : IAgentRunner
    {
        public Task<AgentResult> RunAsync(AgentKind a, AgentRequest r, Action<AgentEvent> e, CancellationToken ct)
        {
            lock (test._calls) test._calls.Add((a, r));
            return Task.FromResult(f(a, r));
        }
    }

    static AgentResult Ok(AgentKind a, string t) => new(true, t, "s" + a, null);
    static AgentResult Limit(string when) => new(false, "", null, "You've hit your usage limit. Try again " + when);

    const string Intake = """{"name":"n","description":"d","requirements":[{"id":"R1","title":"một","accept":"a"}],"level":"medium"}""";
    const string Tested = """{"cases":[{"req":"R1","title":"mở","ok":true,"note":""}]}""";
    static string Plan(params string[] tasks) => $$"""{"level":"medium","summary":"s","design":"thiết kế","tasks":[{{string.Join(",", tasks)}}],"reviewers":["qa"]}""";
    static string T(string id, string staff, string phase = "build", string after = "") =>
        $$"""{"id":"{{id}}","phase":"{{phase}}","staff":"{{staff}}","title":"việc {{id}}","brief":"b","after":[{{(after == "" ? "" : $"\"{after}\"")}}]}""";

    /// <summary>Mọi phòng trả lời sẵn; phần sản xuất ghi một file theo mã việc.</summary>
    static AgentResult Office(AgentKind a, AgentRequest r, string plan)
    {
        var p = r.Prompt;
        if (p.StartsWith("Bạn là Chuyên viên phân tích")) return Ok(a, Intake);
        if (p.StartsWith("Khách hàng vừa") || p.Contains("phân tích phần chuyên môn")) return Ok(a, "tài liệu");
        if (p.StartsWith("Bạn là Giám đốc")) return Ok(a, plan);
        if (p.StartsWith("Phòng thiết kế đã") || p.StartsWith("Nhân viên đã")) return Ok(a, """{"decision":"approve","reason":"ok"}""");
        if (p.StartsWith("Bạn là Kiểm thử viên")) return Ok(a, Tested);
        if (p.StartsWith("Review")) return Ok(a, TeamRunner.Pass);
        File.WriteAllText(Path.Combine(r.WorkDir, Id(r) + ".txt"), a.ToString());
        return Ok(a, "xong");
    }

    static string Id(AgentRequest r) => r.Prompt.Split("PHẦN VIỆC CỦA BẠN: ") is { Length: 2 } x ? x[1][..x[1].IndexOf('.')] : "";

    async Task<(TeamResult Result, Workspace Space)> Go(LeaveBook book, Func<AgentKind, AgentRequest, AgentResult> f)
    {
        var repo = Path.Combine(_root, "dự án");
        Directory.CreateDirectory(repo);
        foreach (var a in new[] { "init", "config core.autocrlf false", "config user.name t", "config user.email t@t" }) await Workspace.GitAsync(repo, null, a.Split(' '));
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a\n");
        await Workspace.GitAsync(repo, null, "add", "-A"); await Workspace.GitAsync(repo, null, "commit", "-m", "init");
        var ws = await Workspace.CreateIsolatedAsync(repo, Path.Combine(_root, "wt"), "việc");
        var r = await new TeamRunner(new Fake(this, f), (_, _) => { }, (t, b) => { lock (_said) _said.Add((t, b)); }, null, _boards.Add)
            .RunAsync("việc", ws, new(TeamMode.Company, null, Enum.GetValues<AgentKind>(), 1, new Dictionary<AgentKind, string>(), Leaves: book), default);
        return (r, ws);
    }

    [Theory]
    [InlineData("You've hit your usage limit. Upgrade to Pro or try again at 3:14 PM.", "12-30 15:14")]
    [InlineData("You've hit your usage limit. Try again in 2 days 3 hours 4 minutes.", "01-01 15:04")]
    [InlineData("You have exhausted your quota on this model. Your quota will reset after 1h2m3s.", "12-30 13:02")]
    [InlineData("You've hit your session limit · resets 9am (Asia/Saigon)", "12-31 09:00")]
    [InlineData("You've hit your weekly limit · resets Jan 3, 7:30pm (Asia/Saigon)", "01-03 19:30")]
    [InlineData("Claude AI usage limit reached|1798635600", "12-30 20:00")]
    [InlineData("You've hit your usage limit.", "12-30 13:00", true)]
    public void Return_time_is_read_from_the_message(string error, string expected, bool guess = false)
    {
        var l = LeaveBook.Diagnose(AgentKind.Codex, "m", new(false, "", null, error), Noon)!;
        Assert.Equal((LeaveReason.Quota, expected, guess), (l.Reason, l.Until!.Value.ToString("MM-dd HH:mm"), l.Estimated));
        Assert.Equal(("m", !error.Contains("this model")), (l.Model, l.Account));
    }

    [Fact] public void Other_errors_are_told_apart()
    {
        LeaveReason? Of(string e) => LeaveBook.Diagnose(AgentKind.Claude, null, new(false, "", null, e), Noon)?.Reason;
        Assert.Equal(LeaveReason.SignedOut, Of("Not logged in · Please run /login"));
        Assert.Equal(LeaveReason.Overloaded, Of("API Error: 529 Overloaded"));
        Assert.Equal(LeaveReason.Overloaded, Of("Server is temporarily limiting requests (not your usage limit)"));
        Assert.Equal(LeaveReason.Offline, Of("getaddrinfo ENOTFOUND api.anthropic.com"));
        Assert.Null(Of("CLI kết thúc mà không trả lời")); Assert.Null(Of("write failed: disk quota exceeded"));
    }

    [Fact] public void Cli_reports_are_read()
    {
        var s = new StreamState();
        StreamParser.Parse(AgentKind.Claude, """{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":1798650000,"rateLimitType":"five_hour","unifiedWindows":{"five_hour":{"utilization":1,"resetsAt":1798650000,"status":"rejected"},"seven_day":{"utilization":0.08,"resetsAt":1799110800,"status":"allowed"}}}}""", s).ToList();
        Assert.Equal([("5 giờ", 1, true), ("tuần", 0.08, false)], s.Limits!.Select(l => (l.Name, l.Used, l.Blocked)));
        // Giờ hồi chính xác lấy từ hạn mức, dù câu báo lỗi chỉ ghi chung chung.
        var l = LeaveBook.Diagnose(AgentKind.Claude, "opus", new(false, "", null, "You've hit your session limit") { Limits = s.Limits }, DateTimeOffset.FromUnixTimeSeconds(1798640000))!;
        Assert.Equal((1798650000, false), (l.Until!.Value.ToUnixTimeSeconds(), l.Estimated));

        var c = CodexLimits.Parse("""{"payload":{"rate_limits":{"primary":{"used_percent":70.0,"window_minutes":300,"resets_at":1798649560},"secondary":{"used_percent":11.0,"window_minutes":10080,"resets_at":1799236360},"credits":null}}}""")!;
        Assert.Equal([("5 giờ", 0.7), ("tuần", 0.11)], c.Select(w => (w.Name, w.Used)));
    }

    [Fact] public void Book_remembers_leave_and_calls_people_back()
    {
        var file = Path.Combine(_root, "nghi-phep.json");
        var book = Book(file);
        Assert.NotNull(book.Note(AgentKind.Codex, "a", Limit("in 2 hours")));
        Assert.Null(book.Note(AgentKind.Codex, "a", Limit("in 2 hours"))); // cùng một đợt nghỉ thì chỉ báo một lần
        Assert.Null(book.Of(AgentKind.Codex, "b")); // chưa gọi tới thì chưa nghỉ, dù hạn mức chung đã hết
        Assert.NotNull(book.Out(AgentKind.Codex));
        Assert.NotNull(book.Note(AgentKind.Codex, "b", Limit("in 2 hours")));
        Assert.NotNull(book.Note(AgentKind.Claude, null, new(false, "", null, "Not logged in")));
        var again = Book(file);
        Assert.Equal(3, again.Current.Count); Assert.NotNull(again.Of(AgentKind.Codex, "b")); Assert.Null(again.Of(AgentKind.Gemini, "x"));
        _now += TimeSpan.FromHours(3);
        Assert.Null(again.Of(AgentKind.Codex, "a")); Assert.NotNull(again.Of(AgentKind.Claude, null));
        again.Recall(AgentKind.Claude);
        Assert.Empty(again.Current); Assert.Equal(3, again.Past.Count);
        File.WriteAllText(file, "hỏng"); Assert.Empty(Book(file).Current);
    }

    [Fact] public void Return_time_falls_back_to_the_last_known_limits()
    {
        var book = Book();
        LimitWindow W(string name, double used, int hours, string? model = null) => new(name, used, Noon.AddHours(hours), model);
        book.Note(AgentKind.Claude, "opus", Ok(AgentKind.Claude, "x") with { Limits = [W("5 giờ", 0.97, 3), W("tuần", 0.4, 90), W("tuần", 0.99, 2, "sonnet")] });
        var l = book.Note(AgentKind.Claude, "opus", new(false, "", null, "You've hit your limit"))!;
        Assert.Equal((Noon.AddHours(3), true, "opus"), (l.Until!.Value, l.Estimated, l.Model));

        // Khung riêng của Sonnet đã cạn không làm Opus nghỉ.
        var other = new AgentResult(false, "", null, "CLI kết thúc mà không trả lời") { Limits = [W("tuần", 1, 90, "sonnet") with { Blocked = true }] };
        Assert.Null(LeaveBook.Diagnose(AgentKind.Claude, "opus", other, Noon));
        Assert.False(LeaveBook.Diagnose(AgentKind.Claude, "sonnet", other, Noon)!.Account);
        // Gọi lại đúng phút hồi mà vẫn bị từ chối: chờ thêm vài phút, không phải tới hôm sau.
        Assert.Equal(Noon.AddMinutes(2), LeaveBook.ReturnTime("Try again at 12:00 PM.", Noon));
        Assert.Equal(Noon.AddSeconds(150), LeaveBook.ReturnTime("Try again at 12:00 PM.", Noon.AddSeconds(30)));
    }

    [Fact] public async Task Only_the_called_model_goes_on_leave_and_is_called_again()
    {
        var spent = true;
        var (r, ws) = await Go(Book(), (a, q) =>
        {
            if (Id(q) == "T1" && a == AgentKind.Codex && spent) { spent = false; return Limit("in 1 hour"); }
            if (Id(q) == "T2") lock (_root) _now += TimeSpan.FromHours(2);
            return Office(a, q, Plan(T("T1", "dev"), T("T2", "junior_dev", after: "T1"), T("T3", "dev", after: "T2")));
        });
        using var _ = ws;
        Assert.Equal(Outcome.Approved, r.Outcome);
        var writes = _calls.Where(c => Id(c.Request) != "").Select(c => (Id(c.Request), c.Agent)).ToList();
        // Lập trình viên dùng model khác của ChatGPT nên vẫn nhận việc; hết giờ nghỉ thì kỹ sư được gọi lại.
        Assert.Contains(("T2", AgentKind.Codex), writes);
        Assert.Equal(("T3", AgentKind.Codex), writes[^1]);
        Assert.Equal("", _boards[^1].Jobs.Single(j => j.Id == "T3").CoverFor);
    }

    [Fact] public async Task Colleague_takes_over_the_half_done_desk()
    {
        var (r, ws) = await Go(Book(), (a, q) =>
        {
            if (Id(q) == "T1" && a == AgentKind.Codex) { File.WriteAllText(Path.Combine(q.WorkDir, "do-dang.txt"), "nửa đầu"); return Limit("in 3 hours"); }
            if (Id(q) == "T1") { Assert.True(File.Exists(Path.Combine(q.WorkDir, "do-dang.txt"))); Assert.Contains("BÀN GIAO", q.Prompt); }
            return Office(a, q, Plan(T("T1", "dev"), T("T2", "dev", after: "T1")));
        });
        using var _ = ws;
        Assert.Equal(Outcome.Approved, r.Outcome);
        Assert.Equal(["T1.txt", "T2.txt", "do-dang.txt"], (await ws.ChangesAsync()).Select(c => c.Path));
        Assert.Single(_calls, c => c.Agent == AgentKind.Codex && c.Request.Access == Access.Write); // đã biết nghỉ thì không gọi nữa
        Assert.All(_boards[^1].Jobs.Where(j => j.Planned), j => Assert.Equal("Kỹ sư phần mềm", j.CoverFor));
        Assert.Contains(_said, s => s.Title.StartsWith("Thông báo nghỉ: ChatGPT") && s.Text.Contains("về lúc 15:00") && s.Text.Contains("Kỹ sư phần mềm") && !s.Text.Contains("Họa sĩ đồ họa"));
    }

    [Fact] public async Task Someone_acts_as_director_until_the_director_returns()
    {
        var (r, ws) = await Go(Book(), (a, q) =>
        {
            if (q.Prompt.StartsWith("Phòng thiết kế đã") && a == AgentKind.Claude) return Limit("in 1 hour");
            if (Id(q) == "T2") lock (_root) _now += TimeSpan.FromHours(2);
            return Office(a, q, Plan(T("T1", "designer", "design"), T("T2", "dev")));
        });
        using var _ = ws;
        Assert.Equal(Outcome.Approved, r.Outcome);
        Assert.Equal([AgentKind.Claude, AgentKind.Codex], _calls.Where(c => c.Request.Prompt.StartsWith("Phòng thiết kế đã")).Select(c => c.Agent));
        Assert.Equal(AgentKind.Claude, _calls.Single(c => c.Request.Prompt.StartsWith("Nhân viên đã")).Agent);
        Assert.Contains(_said, s => s.Title.Contains("tạm quyền Giám đốc kỹ thuật")); Assert.Contains(_said, s => s.Title.Contains("Giám đốc kỹ thuật đi làm lại"));
        Assert.Contains("THIẾT KẾ DỰ ÁN ĐÃ DUYỆT", _calls.Last(c => c.Request.Prompt.StartsWith("Phòng thiết kế đã")).Request.Prompt); // người tạm quyền chưa biết gì nên được kể lại
    }

    [Fact] public async Task Company_closes_when_everyone_is_off_and_reopens_by_itself()
    {
        var (r, ws) = await Go(Book(), (a, q) => _now < Noon.AddHours(2) && Id(q) == "T1" ? Limit(a == AgentKind.Gemini ? "in 2 hours" : "in 4 hours") : Office(a, q, Plan(T("T1", "dev"))));
        using var _ = ws;
        Assert.Contains(_boards, b => b.PausedUntil == Noon.AddHours(2)); Assert.Null(_boards[^1].PausedUntil);
        Assert.Single(_said, s => s.Title == "Công ty tạm đóng cửa");
        Assert.Equal("Gemini", File.ReadAllText(Path.Combine(ws.WorkDir, "T1.txt")));
        Assert.True(_now >= Noon.AddHours(2) && _now < Noon.AddHours(3)); Assert.NotEqual(Outcome.Failed, r.Outcome);
    }

    [Fact] public async Task Long_closure_stops_with_the_reason()
    {
        var (r, ws) = await Go(Book(), (_, _) => Limit("in 3 days"));
        using var _ = ws;
        Assert.Equal(Outcome.Failed, r.Outcome); Assert.Contains("ngày 02/01", r.Summary); Assert.Equal(Noon, _now);
    }

    [Fact] public async Task Missing_artist_does_not_block_the_others()
    {
        var (r, ws) = await Go(Book(), (a, q) => Id(q) == "T1" ? Limit("in 5 hours") : Office(a, q, Plan(T("T1", "artist"), T("T2", "dev2", after: "T1"))));
        using var _ = ws;
        Assert.Contains("CHƯA CÓ ẢNH", _calls.First(c => Id(c.Request) == "T2").Request.Prompt);
        Assert.Contains("VIỆC CHƯA LÀM ĐƯỢC", _calls.First(c => c.Request.Prompt.StartsWith("Nhân viên đã")).Request.Prompt);
        Assert.True(File.Exists(Path.Combine(ws.WorkDir, "T2.txt")));
    }

    [Fact] public async Task Approved_design_is_sliced_before_coding()
    {
        var (r, ws) = await Go(Book(), (a, q) => Office(a, q, Plan(T("T1", "designer", "design"), T("T2", "cutter", "slice", "T1"), T("T3", "cutter", "slice", "T2"), T("T4", "dev", after: "T3"))));
        using var _ = ws;
        Assert.Equal(Outcome.Approved, r.Outcome);
        var order = _calls.Select(c => c.Request.Prompt.StartsWith("Phòng thiết kế đã") ? "duyệt" : Id(c.Request)).Where(x => x != "").ToList();
        Assert.Equal(["T1", "duyệt", "T2", "T3", "T4"], order);
        string Of(string id) => _calls.First(c => Id(c.Request) == id).Request.Prompt;
        Assert.Contains("giống làm file Photoshop", Of("T1")); Assert.Contains("bước cắt giao diện", Of("T2")); Assert.Contains("Dùng lại nguyên mockup", Of("T4"));
        Assert.Contains(_boards, b => b.Stage == CompanyStage.Slicing); Assert.Empty(_boards[^1].Skipped.Except([CompanyStage.Approval, CompanyStage.DesignApproval, CompanyStage.ClientReview]));
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
