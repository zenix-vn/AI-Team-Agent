using AiTeam.Core;
using Xunit;

public class ParserTests
{
    static (StreamState S, List<AgentEvent> E) Run(AgentKind k, params string[] lines)
    {
        var s = new StreamState();
        return (s, lines.SelectMany(l => StreamParser.Parse(k, l, s)).ToList());
    }

    [Fact] public void Claude_text_tool_result()
    {
        var (s, e) = Run(AgentKind.Claude,
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Chào"},{"type":"tool_use","name":"Bash","input":{"command":"git status"}}]},"parent_tool_use_id":null,"session_id":"x"}""",
            """{"type":"result","is_error":false,"result":"Xong","session_id":"x"}""");
        Assert.Equal("x", s.SessionId); Assert.Equal("Xong", s.FinalText); Assert.True(s.Completed);
        Assert.Contains(e, x => x.Kind == EventKind.Tool && x.Text == "Bash git status");
    }

    [Fact] public void Claude_limit_is_error()
    {
        var (s, _) = Run(AgentKind.Claude, """{"type":"result","is_error":true,"result":"You've hit your weekly limit"}""");
        Assert.Contains("limit", s.Error);
    }

    [Fact] public void Codex_final_message_wins()
    {
        var (s, _) = Run(AgentKind.Codex,
            """{"type":"thread.started","thread_id":"t"}""",
            """{"type":"item.completed","item":{"type":"agent_message","text":"đang làm"}}""",
            """{"type":"item.completed","item":{"type":"agent_message","text":"DONE"}}""",
            """{"type":"turn.completed"}""");
        Assert.Equal(("t", "DONE", true), (s.SessionId, s.FinalText, s.Completed));
    }

    [Fact] public void Agy_documented_stream()
    {
        var (s, e) = Run(AgentKind.Gemini,
            """{"event":"init","conversation_id":"c","init":{}}""",
            """{"event":"step_update","step_update":{"state":"DONE","step_type":"tool","tool_name":"run_command","tool_info":{"parameters":{"CommandLine":"echo hi"}}}}""",
            """{"event":"step_update","step_update":{"state":"DONE","step_type":"agent_response","text_delta":"hi"}}""",
            """{"event":"result","result":{"conversation_id":"c","status":"SUCCESS","response":"hi"}}""");
        Assert.Equal(("c", "hi", true), (s.SessionId, s.FinalText, s.Completed)); Assert.Equal(2, e.Count);
    }

    // Rút gọn từ kết quả thật của agy 1.6.6: bị từ chối quyền mà vẫn báo SUCCESS.
    const string Denied = """{"event":"result","result":{"conversation_id":"c","status":"SUCCESS","response":"","denied_actions":[{"action":"command"}]}}""";
    const string ToolError = """{"event":"step_update","step_update":{"state":"ERROR","step_type":"tool","tool_name":"run_command"}}""";
    const string Answer = """{"event":"step_update","step_update":{"state":"DONE","step_type":"agent_response","text_delta":"xong"}}""";

    [Fact] public void Agy_denial_that_ends_turn_is_cut_off() => Assert.True(Run(AgentKind.Gemini, ToolError, Denied).S.CutOffByDenial);

    [Fact] public void Agy_denial_then_answer_is_fine() => Assert.False(Run(AgentKind.Gemini, ToolError, Answer, Denied).S.CutOffByDenial);

    [Fact] public void Garbage_ignored() => Assert.Empty(Run(AgentKind.Codex, "WARNING", "", "{bad").E);

    [Theory]
    [InlineData("ok\nKET_LUAN: DAT", true)]
    [InlineData("**KET_LUAN: DAT**", true)]
    [InlineData("KET_LUAN: CAN_SUA", false)]
    [InlineData("KET_LUAN: DAT\nà không\nKET_LUAN: CAN_SUA", false)]
    [InlineData("tốt", false)]
    public void Verdict(string t, bool ok) => Assert.Equal(ok, TeamRunner.IsApproved(t));

    [Fact] public void Newer_version_sorts_numerically() =>
        Assert.True(CliLocator.VersionIn("x-2.1.358-win32") > CliLocator.VersionIn("x-2.1.99-win32"));

    [Fact] public void Read_only_never_gets_write_flags()
    {
        foreach (var k in Enum.GetValues<AgentKind>())
        {
            var a = string.Join(' ', CliRunner.BuildArgs(k, new("p", ".", Access.ReadOnly, null, "sid")));
            Assert.DoesNotContain("workspace-write", a); Assert.DoesNotContain("auto", a);
            Assert.DoesNotContain("dangerously", a); Assert.Contains("sid", a);
        }
    }

    [Fact] public void Api_keys_are_dropped()
    {
        Assert.True(CliRunner.ShouldDropEnv("OPENAI_API_KEY")); Assert.True(CliRunner.ShouldDropEnv("claude_code_x"));
        Assert.False(CliRunner.ShouldDropEnv("PATH"));
    }
}

class Fake(Func<AgentKind, AgentRequest, AgentResult> f) : IAgentRunner
{
    public readonly List<(AgentKind K, AgentRequest R)> Calls = [];
    public Task<AgentResult> RunAsync(AgentKind a, AgentRequest r, Action<AgentEvent> e, CancellationToken ct)
    { lock (Calls) Calls.Add((a, r)); return Task.FromResult(f(a, r)); }
}

public class CompanyTests
{
    static readonly AgentKind[] All = Enum.GetValues<AgentKind>();
    static AgentResult Ok(string t) => new(true, t, "s", null);
    static bool IsIntake(AgentRequest r) => r.Prompt.StartsWith("Bạn là Chuyên viên phân tích");
    // Giám đốc tiếp nhận, và các phòng viết tài liệu, trước khi chia việc.
    static bool IsPaper(AgentRequest r) => r.Prompt.StartsWith("Khách hàng vừa") || r.Prompt.Contains("phân tích phần chuyên môn");
    static bool IsPlan(AgentRequest r) => r.Prompt.StartsWith("Bạn là Giám đốc");
    static bool IsReview(AgentRequest r) => r.Prompt.StartsWith("Review");
    static bool IsJudge(AgentRequest r) => r.Prompt.StartsWith("Nhân viên đã làm xong");
    const string Hired = """{"name":"Dự án","description":"d","requirements":[{"id":"R1","title":"y","accept":"a"}],"level":"medium"}""";
    const string Small = """{"description":"d","level":"easy","small":{"staff":"junior_dev","title":"t","brief":"b"}}""";
    const string Approve = """{"decision":"approve","reason":"ok"}""";

    static string Plan(string level, params string[] staff) =>
        $$"""Đây: {"level":"{{level}}","summary":"s","tasks":[{{string.Join(",", staff.Select(x => $$"""{"staff":"{{x}}","title":"{{x}}","brief":"b"}"""))}}],"reviewers":["qa"]}""";

    static Fake Company(string plan, Func<int, string>? review = null, Func<int, string>? judge = null, string intake = Hired)
    {
        int n = 0, m = 0;
        return new((_, r) => Ok(IsPaper(r) ? "tài liệu" : IsIntake(r) ? intake : IsPlan(r) ? plan : IsReview(r) ? (review ?? (_ => TeamRunner.Pass))(Interlocked.Increment(ref n))
            : IsJudge(r) ? (judge ?? (_ => Approve))(Interlocked.Increment(ref m)) : "xong"));
    }

    static async Task<TeamResult> Go(IAgentRunner f, AgentKind[]? av = null, int rounds = 2, TeamMode mode = TeamMode.Company, Level? level = null,
        Dictionary<AgentKind, string>? models = null, AgentKind? worker = null) =>
        await new TeamRunner(f, (_, _) => { }, (_, _) => { }).RunAsync("việc", Workspace.Direct(Path.GetTempPath()),
            new(mode, worker, av ?? All, rounds, models ?? [], level), default);

    static string[] Models(Fake f) => f.Calls.Select(c => c.R.Model ?? "?").ToArray();

    [Fact] public async Task Easy_job_skips_directors_second_look()
    {
        var f = Company("", intake: Small);
        Assert.Equal(Outcome.Approved, (await Go(f)).Outcome);
        Assert.Equal(["opus", "sonnet", "gpt-6-luna", "gemini-helium"], Models(f));
        Assert.Equal([Access.ReadOnly, Access.ReadOnly, Access.Write, Access.ReadOnly], f.Calls.Select(c => c.R.Access));
    }

    [Fact] public async Task Director_accepts_in_same_session()
    {
        var f = Company(Plan("medium", "dev", "secretary"));
        Assert.Equal(Outcome.Approved, (await Go(f)).Outcome);
        // Tiếp nhận, phân tích, thiết kế dự án, hai phòng viết tài liệu (không có giao diện), chia việc, hai người làm, tester và người review, nghiệm thu.
        Assert.Equal(["opus", "sonnet", "opus", "gpt-6.2-sol", "gemini-helium", "opus", "gpt-6.2-sol", "haiku", "gemini-helium", "gemini-helium", "opus"], Models(f));
        Assert.Equal("s", f.Calls[^1].R.SessionId);
        Assert.Contains("BÁO CÁO CỦA ĐỒNG NGHIỆP", f.Calls[7].R.Prompt);
    }

    [Fact] public async Task Reviewer_is_another_vendor()
    {
        var f = Company(Plan("easy", "qa"));
        await Go(f);
        Assert.NotEqual(AgentKind.Gemini, f.Calls[^1].K);
    }

    [Fact] public async Task Director_picks_fixer()
    {
        var f = Company(Plan("medium", "dev"), n => n == 1 ? TeamRunner.Fix : TeamRunner.Pass,
            n => n == 1 ? """{"decision":"fix","reason":"r","staff":"tech_lead","brief":"sửa X"}""" : Approve);
        Assert.Equal(Outcome.Approved, (await Go(f)).Outcome);
        var fix = f.Calls.Last(c => c.R.Access == Access.Write).R;
        Assert.Equal("gpt-6.3-astra", fix.Model); Assert.Null(fix.SessionId); Assert.Contains("sửa X", fix.Prompt);
    }

    [Fact] public async Task Same_fixer_continues_session()
    {
        var f = Company(Plan("medium", "dev"), n => n == 1 ? TeamRunner.Fix : TeamRunner.Pass,
            n => n == 1 ? """{"decision":"fix","reason":"r","staff":"dev","brief":"b"}""" : Approve);
        await Go(f);
        Assert.Equal("s", f.Calls.Last(c => c.R.Access == Access.Write).R.SessionId);
    }

    [Fact] public async Task Silent_director_means_escalation()
    {
        var f = Company(Plan("easy", "junior_dev"), n => n == 1 ? TeamRunner.Fix : TeamRunner.Pass, _ => "ừm");
        Assert.Equal(Outcome.Approved, (await Go(f)).Outcome);
        Assert.Equal(["gpt-6-luna", "gpt-6.2-sol"], f.Calls.Where(c => c.R.Access == Access.Write).Select(c => c.R.Model!));
    }

    [Fact] public async Task Gives_up_after_rounds()
    {
        var f = Company(Plan("medium", "dev"), _ => TeamRunner.Fix, _ => """{"decision":"fix","staff":"dev","brief":"b"}""");
        var r = await Go(f, rounds: 1);
        Assert.Equal((Outcome.NotApproved, "b"), (r.Outcome, r.NextBrief));
        Assert.Equal(2, f.Calls.Count(c => c.R.Access == Access.Write));
    }

    [Fact] public async Task Broken_plan_and_unknown_staff_go_to_dev()
    {
        foreach (var plan in new[] { "không có json", Plan("medium", "ngươi_la"), Plan("medium", "director") })
        {
            var f = Company(plan);
            Assert.Equal(Outcome.Approved, (await Go(f)).Outcome);
            Assert.Equal("gpt-6.2-sol", f.Calls.Single(c => c.R.Access == Access.Write).R.Model);
        }
    }

    [Fact] public async Task Researcher_never_writes_and_question_is_answered()
    {
        var f = Company(Plan("medium", "researcher", "dev"));
        await Go(f);
        Assert.Equal([Access.ReadOnly, Access.Write], f.Calls.Where(c => c.R.Prompt.Contains("PHẦN VIỆC CỦA BẠN")).Take(2).Select(c => c.R.Access));
        f = Company("""{"level":"easy","tasks":[],"answer":"Có 2 hàm"}""");
        Assert.Equal(Outcome.Answered, (await Go(f)).Outcome); Assert.Equal(3, f.Calls.Count);
        f = Company("", intake: """{"level":"easy","requirements":[],"answer":"Có 2 hàm"}""");
        Assert.Equal(Outcome.Answered, (await Go(f)).Outcome); Assert.Equal(2, f.Calls.Count);
    }

    [Fact] public async Task Missing_vendor_is_replaced()
    {
        foreach (var gone in All)
        {
            var inner = Company(Plan("medium", "dev"));
            var f = new Fake((k, r) => k == gone ? new(false, "", null, "limit") : inner.RunAsync(k, r, _ => { }, default).Result);
            Assert.Equal(Outcome.Approved, (await Go(f)).Outcome);
            Assert.Equal(Outcome.Approved, (await Go(Company(Plan("medium", "dev")), All.Where(a => a != gone).ToArray())).Outcome);
        }
    }

    [Fact] public async Task Alone_is_never_called_reviewed() =>
        Assert.Equal(Outcome.NotReviewed, (await Go(Company(Plan("medium", "dev")), [AgentKind.Codex])).Outcome);

    [Fact] public async Task Forced_model_applies_to_all_staff_of_that_ai()
    {
        var f = Company(Plan("medium", "junior_dev"));
        await Go(f, models: new() { [AgentKind.Codex] = "my-model" });
        Assert.Equal(("my-model", null), f.Calls.Where(c => c.K == AgentKind.Codex).Select(c => (c.R.Model, c.R.Effort)).Distinct().Single());
    }

    [Fact] public async Task Other_modes_triage_first()
    {
        var f = new Fake((_, r) => Ok(r.Prompt.StartsWith("Đánh giá độ khó") ? "nhỏ\nDO_KHO: DE" : "x"));
        Assert.Equal(Outcome.NotReviewed, (await Go(f, mode: TeamMode.Single)).Outcome);
        Assert.Equal(["haiku", "gpt-6-luna"], Models(f));
        f = new Fake((_, _) => Ok("x"));
        Assert.Equal(Outcome.Answered, (await Go(f, mode: TeamMode.AskAll)).Outcome);
        Assert.Equal(4, f.Calls.Count); Assert.Contains("sonnet", Models(f));
    }

    [Fact] public void Absolute_file_links_are_shortened() =>
        Assert.Equal("xem a.py:12, b.py, c.png và [web](https://x.y/z)",
            TeamRunner.ShortLinks("xem [a.py](file:///C:/w/a.py#L12-L14), [b.py](file:///C:/w/b.py), [c.png](C:/w/c.png) và [web](https://x.y/z)"));

    [Fact] public async Task Chosen_worker_is_not_swapped()
    {
        var f = new Fake((k, _) => k == AgentKind.Gemini ? new(false, "", null, "limit") : Ok("x"));
        Assert.Equal(Outcome.Failed, (await Go(f, mode: TeamMode.Single, level: Level.Easy, worker: AgentKind.Gemini)).Outcome);
    }
}

public class CatalogTests
{
    [Fact] public void Every_cell_has_a_priced_model()
    {
        var c = ModelCatalog.Default();
        foreach (var a in Enum.GetValues<AgentKind>()) foreach (var r in Enum.GetValues<Role>()) foreach (var l in Enum.GetValues<Level>())
        {
            var p = c.Choose(a, r, l);
            Assert.NotNull(c.Cost(a, p, new(1000, 0, 1000, null)));
            Assert.Contains(p.Effort, new[] { "low", "medium", "high" });
        }
    }

    [Fact] public void Staff_table_is_consistent()
    {
        var c = ModelCatalog.Default();
        Assert.Equal(("director", "opus"), (c.Staff[0].Id, c.Staff[0].Model));
        Assert.Equal(c.Staff.Count, c.Staff.Select(s => s.Id).Distinct().Count());
        foreach (var s in c.Staff)
        {
            Assert.Contains(c.Models, m => m.Agent == s.Agent && m.Id == s.Model);
            Assert.All(s.Backup, b => Assert.NotNull(c.Find(b)));
            Assert.Contains(s.Dept, CompanyBoard.Departments);
            if (s.CanWrite && s.Id != "artist") Assert.Contains(s.Backup, b => c.Find(b)!.CanWrite && c.Find(b)!.Agent != s.Agent);
            if (s.EscalateTo != null) Assert.True(c.Find(s.EscalateTo)!.CanWrite);
        }
    }

    [Fact] public void Missing_model_uses_cli_default()
    {
        var c = ModelCatalog.Default();
        c.Available[AgentKind.Gemini] = ["gemini-helium-low"];
        Assert.Equal("gemini-helium", c.Choose(AgentKind.Gemini, Role.Review, Level.Easy).Model);
        Assert.Null(c.Choose(AgentKind.Gemini, Role.Review, Level.Hard).Model);
    }

    [Fact] public void Cost_and_json_roundtrip()
    {
        var c = ModelCatalog.FromJson(ModelCatalog.Default().ToJson());
        Assert.Equal(12.1, c.Cost(AgentKind.Codex, new("gpt-6.2-sol", "low"), new(1_000_000, 1_000_000, 1_000_000, null))!.Value, 6);
        Assert.Equal(0.5, c.Cost(AgentKind.Claude, new("opus", null), new(1, 1, 1, 0.5)));
        Assert.Null(c.Cost(AgentKind.Codex, new(null, null), new(1, 1, 1, null)));
        var part = ModelCatalog.FromJson("""{"Routes":{"Codex":{"Build":["a:low"]}}}""");
        Assert.Equal(new Pick("a", "low"), part.Choose(AgentKind.Codex, Role.Build, Level.Hard));
        Assert.Equal("opus", part.Choose(AgentKind.Claude, Role.Review, Level.Hard).Model);
    }

    [Fact] public void Usage_from_real_streams()
    {
        static Usage U(AgentKind k, string line) { var s = new StreamState(); StreamParser.Parse(k, line, s); return s.Total; }
        Assert.Equal(new Usage(3202, 11520, 83, null), U(AgentKind.Codex, """{"type":"turn.completed","usage":{"input_tokens":14722,"cached_input_tokens":11520,"output_tokens":83}}"""));
        Assert.Equal(new Usage(10, 5, 7, null), U(AgentKind.Gemini, """{"event":"result","result":{"status":"SUCCESS","response":"a","usage":{"input_tokens":10,"output_tokens":7,"cache_read_tokens":5}}}"""));
        Assert.Equal(new Usage(6, 6, 7, 0.02), U(AgentKind.Claude, """{"type":"result","result":"a","total_cost_usd":0.02,"modelUsage":{"a":{"inputTokens":1,"outputTokens":3,"cacheReadInputTokens":6,"cacheCreationInputTokens":3},"b":{"inputTokens":2,"outputTokens":4}}}"""));
        Assert.Equal(new Usage(4, 0, 2, 0.01), new Usage(6, 6, 7, 0.02) - new Usage(2, 6, 5, 0.01));
    }

    [Fact] public void Effort_reaches_each_cli()
    {
        string A(AgentKind k) => string.Join(' ', CliRunner.BuildArgs(k, new("p", ".", Access.Write, "m", null, "low")));
        Assert.Contains("--model m --effort low", A(AgentKind.Claude));
        Assert.Contains("-m m -c model_reasoning_effort=\"low\"", A(AgentKind.Codex));
        Assert.Contains("--model m-low", A(AgentKind.Gemini));
    }
}

public class WorkspaceTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("aiteam").FullName;
    string Repo => Path.Combine(_root, "dự án");

    async Task Init(string autocrlf)
    {
        Directory.CreateDirectory(Path.Combine(Repo, "sub"));
        async Task G(params string[] a) => Assert.Equal(0, (await Workspace.GitAsync(Repo, null, a)).Code);
        await G("init"); await G("config", "core.autocrlf", autocrlf);
        await G("config", "user.name", "t"); await G("config", "user.email", "t@t");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "một\r\nhai\r\nba\r\n");
        File.WriteAllText(Path.Combine(Repo, "sub", "del.txt"), "x\r\n");
        await G("add", "-A"); await G("commit", "-m", "init");
    }

    [Theory] [InlineData("true")] [InlineData("false")]
    public async Task Edit_add_delete_roundtrip(string crlf)
    {
        await Init(crlf);
        using var ws = await Workspace.CreateIsolatedAsync(Path.Combine(Repo, "sub"), Path.Combine(_root, "wt"));
        Assert.EndsWith("sub", ws.WorkDir.TrimEnd('\\'));
        var t = ws.WorktreeRoot!;
        File.WriteAllText(Path.Combine(t, "a.txt"), "một\r\nHAI\r\nba\r\n");
        File.WriteAllBytes(Path.Combine(t, "ảnh.bin"), [0, 1, 2, 255, 0]);
        File.Delete(Path.Combine(t, "sub", "del.txt"));
        Assert.Contains("hai", File.ReadAllText(Path.Combine(Repo, "a.txt")));
        Assert.Null(await ws.ApplyAsync());
        Assert.Equal("một\r\nHAI\r\nba\r\n", File.ReadAllText(Path.Combine(Repo, "a.txt")));
        Assert.Equal(5, File.ReadAllBytes(Path.Combine(Repo, "ảnh.bin")).Length);
        Assert.False(File.Exists(Path.Combine(Repo, "sub", "del.txt")));
        await ws.RemoveAsync();
        Assert.False(Directory.Exists(t));
    }

    [Fact] public async Task Conflict_leaves_project_untouched()
    {
        await Init("false");
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Path.Combine(_root, "wt"));
        File.WriteAllText(Path.Combine(ws.WorkDir, "a.txt"), "AI\r\n");
        File.WriteAllText(Path.Combine(ws.WorkDir, "new.txt"), "AI\r\n");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "tôi sửa\r\n");
        Assert.NotNull(await ws.ApplyAsync());
        Assert.Equal("tôi sửa\r\n", File.ReadAllText(Path.Combine(Repo, "a.txt")));
        Assert.False(File.Exists(Path.Combine(Repo, "new.txt")));
    }

    [Fact] public async Task Agent_commit_still_in_diff()
    {
        await Init("false");
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Path.Combine(_root, "wt"));
        File.WriteAllText(Path.Combine(ws.WorkDir, "n.txt"), "x\n");
        await Workspace.GitAsync(ws.WorkDir, null, "add", "-A");
        await Workspace.GitAsync(ws.WorkDir, null, "commit", "-m", "ai");
        Assert.Contains("n.txt", await ws.DiffAsync());
    }

    [Fact] public async Task Select_literal_paths_and_preserve_bytes()
    {
        await Init("false");
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Path.Combine(_root, "wt"));
        const string name = "ảnh [1] lạ.txt";
        byte[] bytes = [0xff, 0xe9, 10, 0xfe];
        File.WriteAllBytes(Path.Combine(ws.WorkDir, name), bytes);
        File.WriteAllText(Path.Combine(ws.WorkDir, "ảnh 1 lạ.txt"), "giữ lại");
        File.WriteAllText(Path.Combine(ws.WorkDir, "a.txt"), "đổi\r\n");
        File.WriteAllBytes(Path.Combine(ws.WorkDir, "bin.dat"), [0, 1]);
        File.Delete(Path.Combine(ws.WorkDir, "sub", "del.txt"));
        var files = await ws.ChangesAsync();
        Assert.Contains(files, x => x.Path == "bin.dat" && x.Binary);
        Assert.Contains(files, x => x.Path == name && x.Kind == ChangeKind.Added && x.Added == 2);
        Assert.Contains(files, x => x.Kind == ChangeKind.Deleted && x.Removed == 1);
        Assert.Contains(files, x => x.Kind == ChangeKind.Modified && x.Removed == 3);
        Assert.DoesNotContain("giữ lại", await ws.DiffAsync(name));
        Assert.NotNull(await ws.ApplyAsync([]));
        Assert.NotNull(await ws.ApplyAsync(["sub"]));
        Assert.Null(await ws.ApplyAsync([name, "sub/del.txt", "a.txt"]));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(Repo, name)));
        Assert.False(File.Exists(Path.Combine(Repo, "ảnh 1 lạ.txt")));
        Assert.False(File.Exists(Path.Combine(Repo, "sub", "del.txt")));
        Assert.Equal("đổi\r\n", File.ReadAllText(Path.Combine(Repo, "a.txt")));
    }

    [Fact] public async Task Long_selection_checks_all_batches_before_applying()
    {
        await Init("false");
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Path.Combine(_root, "wt"));
        var paths = Enumerable.Range(0, 240).Select(i => $"{i:D3} {new string('x', 145)}.txt").ToArray();
        foreach (var path in paths) File.WriteAllText(Path.Combine(ws.WorkDir, path), "ok");
        File.WriteAllText(Path.Combine(ws.WorkDir, "a.txt"), "AI\r\n");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "xung đột\r\n");
        Assert.NotNull(await ws.ApplyAsync([.. paths, "a.txt"]));
        Assert.False(File.Exists(Path.Combine(Repo, paths[0])));
        Assert.Null(await ws.ApplyAsync(paths));
        Assert.All(paths, p => Assert.True(File.Exists(Path.Combine(Repo, p))));
        Assert.Equal("xung đột\r\n", File.ReadAllText(Path.Combine(Repo, "a.txt")));
    }

    [Fact] public async Task Recovery_validates_metadata_and_excludes_active_copy()
    {
        await Init("false");
        var storage = Path.Combine(_root, "wt");
        using var ws = await Workspace.CreateIsolatedAsync(Path.Combine(Repo, "sub"), storage, "việc");
        var json = ws.WorktreeRoot + ".json";
        File.WriteAllText(Path.Combine(ws.WorkDir, "x"), "y");
        Assert.Null(await Workspace.OpenAsync(storage, json));
        ws.Dispose();
        var original = File.ReadAllText(json);
        File.WriteAllText(json, "{");
        Assert.Empty(await Workspace.DiscoverAsync(storage));
        var bad = new Workspace
        {
            Isolated = true, WorktreeRoot = Repo, WorkDir = Repo, RepoRoot = Repo,
            ProjectDir = Repo, BaseCommit = ws.BaseCommit
        };
        AtomicJson.Write(json, new WorkspaceMetadata(bad, "sai"));
        Assert.Null(await Workspace.OpenAsync(storage, json));
        File.WriteAllText(json, original);
        Assert.Null(await Workspace.OpenAsync(Repo, json));
        Assert.Equal("việc", Assert.Single(await Workspace.DiscoverAsync(storage)).Request);
        using var reopened = (await Workspace.OpenAsync(storage, json))!.Workspace;
        Assert.Null(await Workspace.OpenAsync(storage, json));
        Assert.Contains("sub/x", await reopened.DiffAsync());
        await reopened.RemoveAsync();
        Assert.False(File.Exists(json));
        Assert.False(File.Exists(ws.WorktreeRoot + ".lock"));
    }

    [Fact] public void Read_history_and_legacy_log()
    {
        var store = new HistoryStore(_root);
        var log = store.CreateLog();
        var run = new RunHistory(DateTimeOffset.Now, TimeSpan.FromSeconds(3), Repo, TeamMode.Single, "việc", "Đã dừng", "dừng", 0.1);
        store.Save(log, run);
        File.WriteAllText(Path.ChangeExtension(store.CreateLog(), ".json"), "{");
        var legacy = store.CreateLog();
        var entries = store.Read();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, x => x.Run == run);
        Assert.Contains(entries, x => x.LogPath == legacy && x.Run == null);
    }

    [Fact] public async Task File_list_git_and_plain()
    {
        await Init("false");
        File.WriteAllText(Path.Combine(Repo, ".gitignore"), "secret.env");
        File.WriteAllText(Path.Combine(Repo, "secret.env"), "x");
        File.WriteAllText(Path.Combine(Repo, "mới.txt"), "x");
        var git = await Workspace.ListFilesAsync(Repo);
        Assert.Contains("sub/del.txt", git); Assert.Contains("mới.txt", git); Assert.DoesNotContain("secret.env", git);

        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(Path.Combine(plain, "node_modules")); Directory.CreateDirectory(Path.Combine(plain, "src"));
        File.WriteAllText(Path.Combine(plain, "node_modules", "x.js"), ""); File.WriteAllText(Path.Combine(plain, "src", "a.c"), "");
        Assert.Equal("src/a.c", await Workspace.ListFilesAsync(plain));
        Assert.Contains("bị cắt", await Workspace.ListFilesAsync(plain, 3));
    }

    [Fact] public async Task Non_git_cannot_isolate() => Assert.False(await Workspace.CanIsolateAsync(_root));

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
