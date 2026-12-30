using AiTeam.Core;
using Xunit;

/// <summary>Nhiều nhân viên làm cùng lúc trên bản sao riêng của một repo thật, với AI giả.</summary>
[Collection("Git offline")]
public class CompanyRunTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("aiteam-company-").FullName;
    readonly List<CompanyBoard> _boards = [];
    readonly List<(string Title, string Text)> _said = [];
    string Repo => Path.Combine(_root, "dự án");

    sealed class AsyncFake(Func<AgentRequest, CancellationToken, Task<string?>> f) : IAgentRunner
    {
        public readonly List<AgentRequest> Calls = [];
        public async Task<AgentResult> RunAsync(AgentKind a, AgentRequest r, Action<AgentEvent> e, CancellationToken ct)
        {
            lock (Calls) Calls.Add(r);
            e(new(EventKind.Tool, "Read a.txt"));
            return await f(r, ct) is { } t ? new(true, t, "s" + a, null) : new(false, "", null, "limit");
        }
    }

    const string Intake = """{"name":"Cửa hàng","description":"mô tả","goals":["g"],"requirements":[{"id":"R1","title":"một","accept":"a"},{"id":"R2","title":"hai","accept":"b"}],"level":"medium"}""";
    const string Tested = """{"cases":[{"req":"R1","title":"mở trang","ok":true,"note":""}]}""";
    const string Approve = """{"decision":"approve","reason":"ok","requirements":[{"id":"R1","ok":true},{"id":"R2","ok":false,"note":"thiếu"}]}""";

    static string Plan(params string[] tasks) => $$"""{"level":"medium","summary":"s","tasks":[{{string.Join(",", tasks)}}],"reviewers":["qa"]}""";
    static string T(string id, string staff, string after = "") =>
        $$"""{"id":"{{id}}","staff":"{{staff}}","title":"việc {{id}}","brief":"b","after":[{{(after == "" ? "" : "\"" + after.Replace(",", "\",\"") + "\"")}}]}""";

    static bool Doing(AgentRequest r, string id) => r.Prompt.Contains($"PHẦN VIỆC CỦA BẠN: {id}.");

    /// <summary>Trả lời sẵn cho các phòng khác, còn phần sản xuất do work quyết định.</summary>
    AsyncFake Office(string plan, Func<AgentRequest, CancellationToken, Task<string?>> work, Func<int, string>? judge = null)
    {
        var n = 0;
        return new(async (r, ct) => r.Prompt.StartsWith("Khách hàng vừa") ? """{"note":"chú ý tốc độ","reply":"đã hiểu"}""" : r.Prompt.Contains("phân tích phần chuyên môn") ? "tài liệu của phòng"
            : r.Prompt.StartsWith("Bạn là Chuyên viên phân tích") ? Intake : r.Prompt.StartsWith("Bạn là Giám đốc") ? plan
            : r.Prompt.StartsWith("Phòng thiết kế đã làm xong") ? """{"decision":"approve","reason":"đẹp"}""" : r.Prompt.StartsWith("Bạn là Kiểm thử viên") ? Tested
            : r.Prompt.StartsWith("Review") ? TeamRunner.Pass : r.Prompt.StartsWith("Nhân viên đã làm xong") ? (judge ?? (_ => Approve))(++n) : await work(r, ct));
    }

    async Task<Workspace> Open()
    {
        Directory.CreateDirectory(Repo);
        foreach (var a in new[] { "init", "config core.autocrlf false", "config user.name t", "config user.email t@t" })
            Assert.Equal(0, (await Workspace.GitAsync(Repo, null, a.Split(' '))).Code);
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "một\nhai\nba\n");
        await Workspace.GitAsync(Repo, null, "add", "-A"); await Workspace.GitAsync(Repo, null, "commit", "-m", "init");
        return await Workspace.CreateIsolatedAsync(Repo, Path.Combine(_root, "wt"), "việc");
    }

    Task<TeamResult> Go(IAgentRunner f, Workspace ws, int parallel = 4, int rounds = 1, CancellationToken ct = default,
        Func<CompanyBoard, CancellationToken, Task<string?>>? approve = null) =>
        new TeamRunner(f, (_, _) => { }, (t, b) => { lock (_said) _said.Add((t, b)); }, null, _boards.Add, null, approve)
            .RunAsync("việc", ws, new(TeamMode.Company, null, Enum.GetValues<AgentKind>(), rounds, new Dictionary<AgentKind, string>(), null, null, parallel), ct);

    static void Put(AgentRequest r, string file, string text) => File.WriteAllText(Path.Combine(r.WorkDir, file), text);
    static string Read(Workspace ws, string file) => File.ReadAllText(Path.Combine(ws.WorkDir, file));

    [Fact] public async Task Independent_tasks_run_at_the_same_time_and_are_joined()
    {
        using var ws = await Open();
        var both = new TaskCompletionSource();
        var here = 0;
        var f = Office(Plan(T("T1", "dev"), T("T2", "dev"), T("T3", "secretary", "T1,T2")), async (r, ct) =>
        {
            if (Doing(r, "T3"))
            {
                Assert.True(File.Exists(Path.Combine(r.WorkDir, "T1.txt")) && File.Exists(Path.Combine(r.WorkDir, "T2.txt")));
                Assert.Contains("báo cáo T1", r.Prompt);
                Put(r, "T3.txt", "3");
                return "ok";
            }
            var id = Doing(r, "T1") ? "T1" : "T2";
            Assert.NotEqual(ws.WorkDir, r.WorkDir);
            // Chỉ xong khi cả hai người cùng có mặt, nên chạy lần lượt là hết giờ.
            if (Interlocked.Increment(ref here) == 2) both.SetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            Put(r, id + ".txt", id);
            return "báo cáo " + id;
        });
        Assert.Equal(Outcome.Approved, (await Go(f, ws)).Outcome);
        Assert.Equal(["T1.txt", "T2.txt", "T3.txt"], (await ws.ChangesAsync()).Select(c => c.Path));
        Assert.False(Directory.Exists(ws.WorktreeRoot + ".ban"));
        Assert.Equal(2, (await Workspace.GitAsync(Repo, null, "worktree", "list")).Out.Trim().Split('\n').Length);

        var busy = _boards.First(b => b.Jobs.Count(j => j is { Planned: true, State: JobState.Working }) == 2).Jobs.Where(j => j.Planned && j.Active).ToList();
        Assert.Equal(2, busy.Select(j => j.Person).Distinct().Count()); // cùng chức vụ nhưng là hai người
        var end = _boards[^1];
        Assert.Equal((CompanyStage.Delivered, 100, "Cửa hàng"), (end.Stage, end.Percent, end.Brief!.Name));
        Assert.Equal([true, false], end.Brief.Requirements.Select(q => q.Met)); Assert.Equal("thiếu", end.Brief.Requirements[1].Note);
        Assert.All(end.Jobs, j => Assert.Equal(JobState.Done, j.State));
        Assert.Contains(_boards, b => b.Jobs.Any(j => j.Activity == "Read a.txt"));
        Assert.True(_boards.Zip(_boards.Skip(1)).All(p => p.First.Percent <= p.Second.Percent));

        var store = new BoardStore(Path.Combine(_root, "boards"));
        store.Save(Repo, end);
        Assert.Equal(end.Jobs.Count, store.Load(Repo.ToUpperInvariant() + "\\")!.Jobs.Count); Assert.Null(store.Load(_root));
    }

    [Fact] public async Task Parallel_limit_is_respected()
    {
        using var ws = await Open();
        int now = 0, most = 0;
        var f = Office(Plan(T("T1", "dev"), T("T2", "dev"), T("T3", "dev"), T("T4", "dev")), async (r, ct) =>
        {
            lock (_root) most = Math.Max(most, ++now);
            // Chờ người thứ hai; người thứ ba nếu lọt vào sẽ bị đếm.
            for (var i = 0; i < 200 && Volatile.Read(ref most) < 2; i++) await Task.Delay(50, ct);
            await Task.Delay(300, ct);
            Put(r, Guid.NewGuid() + ".txt", "x");
            lock (_root) now--;
            return "ok";
        });
        await Go(f, ws, parallel: 2);
        Assert.Equal(2, most); Assert.Equal(4, (await ws.ChangesAsync()).Count);
    }

    [Fact] public async Task Same_line_is_merged_by_the_person_who_joins_second()
    {
        using var ws = await Open();
        var both = new TaskCompletionSource();
        var here = 0;
        var f = Office(Plan(T("T1", "dev"), T("T2", "dev2")), async (r, ct) =>
        {
            if (r.Prompt.Contains("trùng chỗ"))
            {
                Assert.Contains("<<<<<<<", File.ReadAllText(Path.Combine(r.WorkDir, "a.txt"))); Assert.NotNull(r.SessionId);
                Assert.DoesNotContain("<<<<<<<", Read(ws, "a.txt")); // bản chung không bao giờ có dấu xung đột
                Put(r, "a.txt", "một\nHAI 1+2\nba\n");
                return "đã hợp nhất";
            }
            if (Interlocked.Increment(ref here) == 2) both.SetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            Put(r, "a.txt", $"một\nhai {(Doing(r, "T1") ? 1 : 2)}\nba\n");
            return "ok";
        });
        Assert.Equal(Outcome.Approved, (await Go(f, ws)).Outcome);
        Assert.Equal("một\nHAI 1+2\nba\n", Read(ws, "a.txt"));
    }

    [Fact] public async Task Failed_part_blocks_only_what_needs_it_and_is_fixed_later()
    {
        using var ws = await Open();
        var f = Office(Plan(T("T1", "dev"), T("T2", "dev"), T("T3", "dev", "T1")), (r, _) =>
        {
            if (Doing(r, "T1")) return Task.FromResult<string?>(null);
            Assert.False(Doing(r, "T3"));
            Put(r, Doing(r, "T2") ? "T2.txt" : Doing(r, "S1.1") ? "s1.txt" : "s2.txt", "x");
            return Task.FromResult<string?>("ok");
        }, n => n == 1 ? """{"decision":"fix","reason":"thiếu","fixes":[{"staff":"senior_dev","title":"x","brief":"1"},{"staff":"designer","title":"y","brief":"2"}]}""" : Approve);
        Assert.Equal(Outcome.Approved, (await Go(f, ws)).Outcome);
        Assert.Contains("VIỆC CHƯA LÀM ĐƯỢC", f.Calls.First(c => c.Prompt.StartsWith("Nhân viên đã làm xong")).Prompt);
        Assert.Equal(["T2.txt", "s1.txt", "s2.txt"], (await ws.ChangesAsync()).Select(c => c.Path));
        Assert.Equal([JobState.Failed, JobState.Done, JobState.Blocked], _boards[^1].Jobs.Where(j => j.Id[0] == 'T').Select(j => j.State));
    }

    [Fact] public async Task Fix_goes_back_to_the_same_person_with_colleagues_work()
    {
        using var ws = await Open();
        var f = Office(Plan(T("T1", "dev2"), T("T2", "designer")), (r, _) =>
        {
            if (r.Prompt.StartsWith("Phần đã làm chưa đạt"))
            {
                Assert.Equal("sClaude", r.SessionId); Assert.True(File.Exists(Path.Combine(r.WorkDir, "T2.txt")));
                Put(r, "T1.txt", "đã sửa");
            }
            else Put(r, Doing(r, "T1") ? "T1.txt" : "T2.txt", "x");
            return Task.FromResult<string?>("ok");
        }, n => n == 1 ? """{"decision":"fix","reason":"r","fixes":[{"staff":"dev2","brief":"b","task":"T1"}]}""" : Approve);
        Assert.Equal(Outcome.Approved, (await Go(f, ws)).Outcome);
        Assert.Equal("đã sửa", Read(ws, "T1.txt"));
        // Claude chỉ tìm thấy phiên cũ khi chạy ở đúng thư mục cũ.
        Assert.Equal(f.Calls.First(c => Doing(c, "T1")).WorkDir, f.Calls.Single(c => c.Prompt.StartsWith("Phần đã làm chưa đạt")).WorkDir);
    }

    [Fact] public async Task Client_feedback_on_the_plan_is_analyzed_and_added_to_the_documents()
    {
        using var ws = await Open();
        var asked = 0;
        var f = new AsyncFake((r, _) =>
        {
            var p = r.Prompt;
            string Answer()
            {
                if (p.StartsWith("Khách hàng vừa gửi")) return """{"note":"chú ý tốc độ","reply":"đã hiểu"}""";
                if (p.StartsWith("Khách hàng vừa góp ý")) { Assert.Contains("bỏ phần hai", p); return """{"note":"sửa R2","reply":"sẽ bỏ"}"""; }
                if (p.StartsWith("Bạn là Chuyên viên phân tích")) { Assert.Contains("chú ý tốc độ", p); return Intake; }
                if (p.StartsWith("Khách hàng đã xem hồ sơ"))
                {
                    Assert.Contains("bỏ phần hai", p); Assert.Contains("sửa R2", p); Assert.Equal("sClaude", r.SessionId);
                    return """{"name":"Cửa hàng","description":"mô tả mới","requirements":[{"id":"R1","title":"một","accept":"a"}],"level":"medium","changes":["bỏ R2"]}""";
                }
                if (p.Contains("chưa chia việc ở bước này"))
                {
                    Assert.Equal(asked == 1, p.Contains("mô tả mới"));
                    return asked == 0 ? """{"level":"medium","summary":"bản một","design":"hai màn hình","interface":true}""" : """{"level":"medium","summary":"bản hai","design":"một màn hình","interface":false,"changes":["còn một màn hình"]}""";
                }
                // Các phòng chuyên môn và việc chia việc chỉ bắt đầu sau khi khách đã đồng ý.
                Assert.Equal(2, asked);
                if (p.Contains("phân tích phần chuyên môn")) { Assert.Contains("một màn hình", p); return "tài liệu của " + p.Split(" trong ")[0]; }
                if (p.StartsWith("Bạn là Giám đốc")) { Assert.Contains("tài liệu của Bạn là Kỹ sư cao cấp", p); return Plan(T("T9", "dev")); }
                if (p.StartsWith("Bạn là Kiểm thử viên")) { Assert.Contains("KẾ HOẠCH KIỂM THỬ", p); return Tested; }
                if (p.StartsWith("Review")) return TeamRunner.Pass;
                if (p.StartsWith("Nhân viên đã làm xong")) return Approve;
                Assert.Contains("tài liệu của Bạn là Kỹ sư cao cấp", p);
                Put(r, "x.txt", "x");
                return "ok";
            }
            return Task.FromResult<string?>(Answer());
        });
        await Go(f, ws, approve: (b, _) =>
        {
            if (b.Stage == CompanyStage.ClientReview) return Task.FromResult<string?>(null);
            Assert.Equal(CompanyStage.Approval, b.Stage); Assert.DoesNotContain(b.Jobs, j => j.Planned);
            return Task.FromResult(asked++ == 0 ? "bỏ phần hai" : null);
        });
        var end = _boards[^1];
        Assert.Equal((2, CompanyStage.Delivered, "mô tả mới"), (asked, end.Stage, end.Brief!.Description));
        Assert.Equal(["Hồ sơ yêu cầu 1 ", "Thiết kế dự án 1 ", "Hồ sơ yêu cầu 2 - bỏ R2", "Thiết kế dự án 2 - còn một màn hình"], end.Docs!.Take(4).Select(d => $"{d.Title} {d.Version} {d.Change}"));
        Assert.Equal(["Kế hoạch công việc", "Kế hoạch kiểm thử", "Thiết kế kỹ thuật"], end.Docs!.Skip(4).Select(d => d.Title).Order(StringComparer.Ordinal));
        Assert.Contains(CompanyStage.DesignApproval, end.Skipped);
    }

    [Fact] public async Task Client_approves_the_interface_before_it_is_sliced_and_coded()
    {
        using var ws = await Open();
        var seen = 0;
        var order = new List<string>();
        void Log(string x) { lock (order) order.Add(x); }
        var plan = Plan(T("T1", "designer"), T("T2", "cutter", "T1"), T("T3", "dev", "T2"));
        var f = Office(plan, (r, _) =>
        {
            if (r.Prompt.StartsWith("Khách hàng đã xem bản thiết kế giao diện"))
            {
                Assert.Contains("thêm trang tin tức", r.Prompt); Log("tiếp nhận");
                return Task.FromResult<string?>("""{"decision":"fix","reason":"thêm trang","scope":true,"fixes":[{"staff":"designer","brief":"vẽ trang tin tức"}]}""");
            }
            if (r.Prompt.StartsWith("Khách hàng đã xem hồ sơ")) { Log("bổ sung hồ sơ"); return Task.FromResult<string?>(Intake.Replace("mô tả", "có tin tức").Replace("\"level\"", "\"changes\":[\"thêm R3\"],\"level\"")); }
            var id = new[] { "T1", "T2", "T3", "T4", "T5", "T6", "S1.1" }.First(x => Doing(r, x) || x == "S1.1");
            Log(id); Put(r, id + ".txt", id);
            return Task.FromResult<string?>("ok");
        });
        var r = await Go(f, ws, approve: (b, _) =>
        {
            if (b.Stage != CompanyStage.DesignApproval) return Task.FromResult<string?>(null);
            Log("trình khách");
            Assert.True(File.Exists(Path.Combine(ws.WorkDir, "T1.txt")));
            return Task.FromResult(seen++ == 0 ? "thêm trang tin tức" : null);
        });
        Assert.Equal((Outcome.Approved, 2), (r.Outcome, seen));
        Assert.Equal(["T1", "trình khách", "tiếp nhận", "bổ sung hồ sơ", "S1.1", "trình khách", "T5", "T6"], order.Where(x => x != "T4")); // chia lại phần còn lại theo yêu cầu mới
        Assert.Contains(_boards[^1].Docs!, d => d is { Title: "Hồ sơ yêu cầu", Version: 2, Change: "- thêm R3" });
        Assert.Contains(f.Calls, c => c.Prompt.Contains("đừng tạo việc design")); Assert.Contains(_boards[^1].Jobs, j => j is { Id: "T1", State: JobState.Done });
        Assert.DoesNotContain(_boards[^1].Jobs, j => j.Id is "T2" or "T3");
    }

    [Fact] public async Task Design_is_approved_by_the_director_before_coding_starts()
    {
        using var ws = await Open();
        var reviews = 0;
        var order = new List<string>();
        var plan = Plan(T("T1", "designer"), T("T2", "designer", "T1"), T("T3", "designer", "T1"), T("T4", "dev", "T2"), T("T5", "designer", "T4"));
        var office = Office(plan, (r, _) =>
        {
            var id = new[] { "T1", "T2", "T3", "T4", "T5", "S1.1" }.First(x => Doing(r, x) || x == "S1.1");
            lock (order) order.Add(id);
            if (id is "T2" or "T3") Assert.True(File.Exists(Path.Combine(r.WorkDir, "T1.txt")));
            Put(r, id + ".txt", id);
            return Task.FromResult<string?>("ok");
        });
        var f = new AsyncFake(async (r, ct) =>
        {
            if (!r.Prompt.StartsWith("Phòng thiết kế đã làm xong")) return (await office.RunAsync(default, r, _ => { }, ct)).Text;
            lock (order) order.Add("duyệt");
            return ++reviews == 1 ? """{"decision":"fix","reason":"màu","fixes":[{"staff":"designer","brief":"đổi màu"}]}""" : """{"decision":"approve","reason":"đẹp"}""";
        });
        Assert.Equal(Outcome.Approved, (await Go(f, ws)).Outcome);
        Assert.Equal(["T1", "duyệt", "S1.1", "duyệt", "T4", "T5"], order.Where(x => x is not ("T2" or "T3")));
        Assert.True(order.IndexOf("T2") < order.IndexOf("duyệt") && order.IndexOf("T3") < order.IndexOf("duyệt"));
        Assert.Contains(CompanyStage.Approval, _boards[^1].Skipped); Assert.DoesNotContain(CompanyStage.Design, _boards[^1].Skipped);
    }

    [Fact] public async Task Failed_test_is_fixed_and_tested_again_without_touching_the_product()
    {
        using var ws = await Open();
        var tests = 0;
        var office = Office(Plan(T("T1", "dev")), (r, _) => { Put(r, "x.txt", r.Prompt.StartsWith("Phần đã làm chưa đạt") ? "2" : "1"); return Task.FromResult<string?>("ok"); },
            n => n == 1 ? """{"decision":"fix","reason":"lỗi","fixes":[{"staff":"dev","brief":"sửa"}]}""" : Approve);
        var f = new AsyncFake(async (r, ct) =>
        {
            if (!r.Prompt.StartsWith("Bạn là Kiểm thử viên") || r.Prompt.Contains("phân tích phần chuyên môn")) return (await office.RunAsync(default, r, _ => { }, ct)).Text;
            Put(r, "rac.txt", "script tạm");
            if (++tests == 1) return """{"cases":[{"req":"R1","title":"nhập sai","ok":false,"note":"không báo lỗi"}]}""";
            Assert.Contains("nhập sai", r.Prompt);
            return Tested;
        });
        Assert.Contains("1/1", (await Go(f, ws)).Summary);
        Assert.Equal(2, tests); Assert.Equal(["x.txt"], (await ws.ChangesAsync()).Select(c => c.Path));
        Assert.Contains(f.Calls, c => c.Prompt.StartsWith("Nhân viên đã làm xong") && c.Prompt.Contains("LỖI R1: nhập sai"));
    }

    [Fact] public async Task Client_feedback_on_the_product_is_done_and_shown_again()
    {
        using var ws = await Open();
        var seen = 0;
        var f = Office(Plan(T("T1", "dev")), (r, _) =>
        {
            if (r.Prompt.StartsWith("Khách hàng đã xem sản phẩm"))
                return Task.FromResult<string?>("""{"decision":"fix","reason":"thêm","fixes":[{"staff":"dev","brief":"làm nút to"},{"staff":"designer","brief":"đổi màu"}]}""");
            Put(r, r.Prompt.Contains("làm nút to") ? "nut.txt" : r.Prompt.Contains("đổi màu") ? "mau.txt" : "x.txt", "x");
            return Task.FromResult<string?>("ok");
        });
        var r = await Go(f, ws, approve: (b, _) => Task.FromResult(b.Stage == CompanyStage.ClientReview && seen++ == 0 ? "nút bé quá" : null));
        Assert.Equal((Outcome.Approved, 2), (r.Outcome, seen)); Assert.StartsWith("Bạn đã nghiệm thu", r.Summary);
        Assert.Equal(["mau.txt", "nut.txt", "x.txt"], (await ws.ChangesAsync()).Select(c => c.Path));
    }

    [Fact] public async Task Stopping_keeps_finished_and_half_done_work()
    {
        using var ws = await Open();
        using var stop = new CancellationTokenSource();
        var f = Office(Plan(T("T1", "dev"), T("T2", "dev")), async (r, ct) =>
        {
            Put(r, Doing(r, "T1") ? "T1.txt" : "T2.txt", "x");
            if (Doing(r, "T2")) { await Task.Delay(1500, default); stop.Cancel(); }
            else return "ok";
            ct.ThrowIfCancellationRequested();
            return "";
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Go(f, ws, ct: stop.Token));
        Assert.Equal(["T1.txt", "T2.txt"], (await ws.ChangesAsync()).Select(c => c.Path));
        Assert.Equal(CompanyStage.Stopped, _boards[^1].Stage); Assert.DoesNotContain(_boards[^1].Jobs, j => j.Active);
        Assert.False(Directory.Exists(ws.WorktreeRoot + ".ban"));
    }

    [Fact] public void Plan_order_survives_bad_ids()
    {
        static WorkItem I(string id, params string[] after) => new(id, "dev", id, "b", false, after, []);
        var a = TeamRunner.Arrange([I("C", "a", "lạ"), I("A"), I("A"), I("", "C")]);
        Assert.Equal(["A", "C", "T3", "T4"], a.Select(x => x.Id).OrderBy(x => x, StringComparer.Ordinal));
        for (var i = 0; i < a.Count; i++) Assert.All(a[i].After, n => Assert.Contains(a.Take(i), x => x.Id == n));
        Assert.Equal(2, TeamRunner.Arrange([I("A", "B"), I("B", "A")]).Count); // vòng lặp
    }

    [Fact] public void Old_staff_file_gets_departments_and_new_roles()
    {
        var c = ModelCatalog.Default();
        c.Staff = c.Staff.Where(s => s.Id is not ("analyst" or "artist" or "tester")).Select(s => s with { Dept = "" }).ToList();
        c.Staff[0] = c.Staff[0] with { Title = "Giám đốc dự án", Model = "sonnet" };
        var now = ModelCatalog.FromJson(c.ToJson());
        Assert.Equal(("Giám đốc kỹ thuật", "sonnet"), (now.Staff[0].Title, now.Staff[0].Model));
        Assert.NotNull(now.Find("analyst")); Assert.NotNull(now.Find("tester")); Assert.All(now.Staff, s => Assert.Contains(s.Dept, CompanyBoard.Departments));
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
