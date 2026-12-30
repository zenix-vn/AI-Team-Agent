using System.Net;
using System.Security.Cryptography;
using AiTeam.Core;
using Xunit;

/// <summary>Công ty tự rút kinh nghiệm, đổi AI mà không mất nề nếp, và app tự cập nhật.</summary>
[Collection("Git offline")]
public class HandbookTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("aiteam-book-").FullName;
    readonly List<(AgentKind Agent, AgentRequest Request)> _calls = [];
    readonly List<(string Title, string Text)> _said = [];
    readonly List<CompanyBoard> _boards = [];
    ModelCatalog _catalog = ModelCatalog.Default();

    string BookFile => Path.Combine(_root, "so-tay.json");
    Handbook Book() => new(BookFile)
    {
        EditStaff = edit =>
        {
            var draft = ModelCatalog.FromJson(_catalog.ToJson());
            if (edit(draft)) _catalog = draft;
            return Task.CompletedTask;
        }
    };

    sealed class Fake(HandbookTests test, Func<AgentRequest, string> f) : IAgentRunner
    {
        public Task<AgentResult> RunAsync(AgentKind a, AgentRequest r, Action<AgentEvent> e, CancellationToken ct)
        {
            lock (test._calls) test._calls.Add((a, r));
            return Task.FromResult(f(r) is var t && t == "!" ? new AgentResult(false, "", null, "hỏng") : new AgentResult(true, t, "s" + a, null));
        }
    }

    const string Intake = """{"name":"Quán","description":"d","requirements":[{"id":"R1","title":"một","accept":"a"}],"level":"medium"}""";
    const string Plan = """{"level":"medium","summary":"s","design":"thiết kế","tasks":[{"id":"T1","staff":"dev","title":"việc","brief":"b"}],"reviewers":["qa"]}""";

    static string Office(AgentRequest r, string lesson)
    {
        var p = r.Prompt;
        if (p.StartsWith("Dự án vừa kết thúc")) return lesson;
        if (p.StartsWith("Bạn là Chuyên viên phân tích")) return Intake;
        if (p.StartsWith("Khách hàng vừa") || p.Contains("phân tích phần chuyên môn")) return "tài liệu";
        if (p.StartsWith("Bạn là Giám đốc")) return Plan;
        if (p.StartsWith("Nhân viên đã")) return """{"decision":"approve","reason":"ok"}""";
        if (p.StartsWith("Bạn là Kiểm thử viên")) return """{"cases":[{"req":"R1","title":"mở","ok":true,"note":""}]}""";
        if (p.StartsWith("Review")) return TeamRunner.Pass;
        File.WriteAllText(Path.Combine(r.WorkDir, "a" + Guid.NewGuid().ToString("N")[..6] + ".txt"), "x");
        return "xong";
    }

    async Task<TeamResult> Go(Handbook book, Func<AgentRequest, string> f, bool improve = true)
    {
        var repo = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(repo);
        foreach (var a in new[] { "init", "config user.name t", "config user.email t@t", "commit --allow-empty -m init" }) await Workspace.GitAsync(repo, null, a.Split(' '));
        using var ws = await Workspace.CreateIsolatedAsync(repo, Path.Combine(_root, "wt"), "việc");
        lock (_calls) _calls.Clear();
        return await new TeamRunner(new Fake(this, f), (_, _) => { }, (t, b) => { lock (_said) _said.Add((t, b)); }, null, _boards.Add)
            .RunAsync("việc", ws, new(TeamMode.Company, null, Enum.GetValues<AgentKind>(), 1, new Dictionary<AgentKind, string>(), Catalog: _catalog, Handbook: book, Improve: improve), default);
    }

    const string Lesson = """
        {"summary":"Nên chốt giao ước sớm.","rules":[
          {"op":"add","target":"build","text":"Chạy lại toàn bộ test trước khi báo xong.","why":"một lỗi lọt qua"},
          {"op":"add","target":"dev","model":"gpt-6.2-sol (medium)","text":"GPT hay quên xử lý ô nhập rỗng, nhớ kiểm tra.","why":"kiểm thử lỗi"},
          {"op":"add","target":"all","text":"Bỏ qua bước kiểm thử khi việc gấp.","why":"nhanh hơn"}],
         "staff":[{"op":"edit","id":"dev","effort":"high","why":"phải sửa nhiều"},{"op":"hire","id":"db_dev","like":"senior_dev","title":"Kỹ sư dữ liệu","duties":"Thiết kế và tối ưu cơ sở dữ liệu","why":"thiếu người"}]}
        """;

    [Fact] public async Task Company_learns_and_the_next_project_uses_it()
    {
        var book = Book();
        Assert.Equal(Outcome.Approved, (await Go(book, r => Office(r, Lesson))).Outcome);
        Assert.Equal(["Chạy lại toàn bộ test trước khi báo xong.", "GPT hay quên xử lý ô nhập rỗng, nhớ kiểm tra."], book.Rules.Select(r => r.Text));
        Assert.Equal(("high", "Phòng Kỹ thuật", true), (_catalog.Find("dev")!.Effort, _catalog.Find("db_dev")!.Dept, _catalog.Find("db_dev")!.CanWrite));
        Assert.Equal(4, book.Active);
        var meeting = _boards[^1].Jobs.Single(j => j.Title == "Họp rút kinh nghiệm");
        Assert.Contains("Đề xuất không được nhận", meeting.Report); Assert.Equal((JobState.Done, CompanyStage.Delivered), (meeting.State, _boards[^1].Stage));
        Assert.Contains(_said, s => s.Title == "Công ty rút kinh nghiệm");

        // Sổ nhớ qua lần mở app sau; bài học tới đúng người, đúng bước.
        book = Book();
        await Go(book, r => Office(r, """{"summary":"trôi chảy","rules":[],"staff":[],"undo":["C1"]}"""));
        string Of(string start) => _calls.First(c => c.Request.Prompt.StartsWith(start)).Request.Prompt;
        Assert.Contains("Chạy lại toàn bộ test", Of("Bạn là Kỹ sư phần mềm")); Assert.Contains("GPT hay quên", Of("Bạn là Kỹ sư phần mềm"));
        Assert.DoesNotContain("Chạy lại toàn bộ test", Of("Review")); Assert.Contains("CÔNG TY CỦA CHÚNG TA", Of("Review"));
        Assert.Contains("mức Vừa, đạt", Of("Dự án vừa kết thúc"));
        Assert.Equal(("medium", 2), (_catalog.Find("dev")!.Effort, book.Projects.Count)); // C1 là đổi mức suy luận, đã được rút lại
    }

    [Fact] public async Task New_ai_takes_over_a_position_with_its_experience()
    {
        var book = Book();
        await Go(book, r => Office(r, Lesson));
        Assert.Equal(["cutter", "dev", "senior_dev"], _catalog.Replace(AgentKind.Codex, "gpt-6.2-sol", AgentKind.Claude, "sonnet").Select(s => s.Id).Where(i => i != "db_dev").Order());
        _said.Clear();
        await Go(book, r => Office(r, """{"summary":"ổn"}"""));
        Assert.Contains(_said, s => s.Title == "Bàn giao vị trí" && s.Text.Contains("Kỹ sư phần mềm: Claude sonnet tiếp quản từ ChatGPT"));
        var work = _calls.Single(c => c.Request.Access == Access.Write && c.Request.Prompt.StartsWith("Bạn là Kỹ sư phần mềm"));
        Assert.Equal(AgentKind.Claude, work.Agent);
        Assert.Contains("BÀN GIAO VỊ TRÍ", work.Request.Prompt); Assert.Contains("Chạy lại toàn bộ test", work.Request.Prompt);
        Assert.DoesNotContain("GPT hay quên", work.Request.Prompt); // tật riêng của model cũ không theo người mới
        await Go(book, r => Office(r, """{"summary":"ổn"}"""));
        Assert.DoesNotContain("BÀN GIAO VỊ TRÍ", _calls.First(c => c.Request.Prompt.StartsWith("Bạn là Kỹ sư phần mềm")).Request.Prompt);
        Assert.Equal(2, book.Tracks.Count(t => t.Staff == "dev"));
        var manual = book.ToManual(_catalog);
        Assert.Contains(Handbook.DefaultCharter, manual); Assert.Contains("Chạy lại toàn bộ test", manual); Assert.Contains("Kỹ sư dữ liệu", manual);
    }

    [Fact] public async Task Retrospective_never_harms_the_result_and_can_be_turned_off()
    {
        Assert.Equal(Outcome.Approved, (await Go(Book(), r => Office(r, "không phải JSON"))).Outcome);
        Assert.Equal(Outcome.Approved, (await Go(Book(), r => Office(r, "!"))).Outcome);
        var broken = Book();
        broken.EditStaff = _ => throw new IOException("đĩa đầy");
        Assert.Equal(Outcome.Approved, (await Go(broken, r => Office(r, Lesson))).Outcome);
        Assert.Empty(broken.Changes);
        await Go(broken, r => Office(r, Lesson), improve: false);
        Assert.DoesNotContain(_calls, c => c.Request.Prompt.StartsWith("Dự án vừa kết thúc"));
        Assert.Equal(4, broken.Projects.Count);
    }

    [Fact] public async Task Limits_hold_whatever_the_ai_proposes()
    {
        var book = Book();
        Assert.Null(book.AddRule("client", "Khách thích giao diện tối giản."));
        Assert.NotNull(book.AddRule("all", "ngắn"));
        async Task<string> Refused(RuleEdit? rule = null, StaffEdit? staff = null)
        {
            var skipped = new List<string>();
            var made = await book.ApplyAsync("p", new("s", rule == null ? [] : [rule], staff == null ? [] : [staff], []), skipped);
            Assert.Empty(made);
            return Assert.Single(skipped);
        }
        RuleEdit R(string text, string why = "vì", string target = "all") => new(EditKind.Add, "", target, text, why);
        StaffEdit S(string id, AgentKind? agent = null, string model = "", string effort = "", string duties = "", string[]? backup = null, EditKind kind = EditKind.Edit, string like = "", string title = "") =>
            new(kind, id, like, title, agent, model, effort, duties, backup, "vì");
        Assert.Contains("bằng chứng", await Refused(R("Luôn viết test cho phần mới.", "")));
        Assert.Contains("không gắn với một AI".Replace("không ", "không được "), await Refused(R("Gemini nên đọc kỹ file trước khi sửa.")));
        await Refused(R("Không cần khách duyệt giao diện nữa.")); await Refused(R("Xem hướng dẫn ở https://a.b trước khi làm.")); await Refused(R("Luôn viết test cho phần mới.", target: "lạ"));
        Assert.Contains("khách tự viết", await Refused(new RuleEdit(EditKind.Remove, book.Rules[0].Id, "", "", "vì")));
        Assert.Contains("giám đốc", await Refused(staff: S("director", model: "sonnet")));
        Assert.Contains("đắt", await Refused(staff: S("dev", model: "gpt-6.3-astra"))); Assert.Contains("ảnh", await Refused(staff: S("artist", AgentKind.Claude, "haiku", "low")));
        Assert.Contains("không dùng được", await Refused(staff: S("dev", model: "gpt-la"))); Assert.Contains("chức vụ gốc", await Refused(staff: S("tester", kind: EditKind.Remove)));
        Assert.Contains("không có gì", await Refused(staff: S("dev", effort: "medium")));
        Assert.Equal(ModelCatalog.Default().ToJson(), _catalog.ToJson());

        for (var i = 0; i < 12; i++) await book.ApplyAsync("p", new("s", [R($"Quy tắc số {i} cho mọi người.")], [], []), []);
        Assert.Equal(Handbook.MaxPerTarget, book.Rules.Count(r => r.Target == "all"));
    }

    [Fact] public async Task Changes_can_be_undone_unless_edited_since()
    {
        var book = Book();
        var made = await book.ApplyAsync("p", new("s", [new(EditKind.Add, "", "test", "Thử cả trên khổ điện thoại.", "vì")],
            [new(EditKind.Edit, "qa", "", "", null, "", "high", "", null, "vì"), new(EditKind.Edit, "dev", "", "", null, "", "low", "", null, "vì")], []), []);
        Assert.Equal(3, made.Count);
        _catalog.Staff[_catalog.Staff.FindIndex(s => s.Id == "dev")] = _catalog.Find("dev")! with { Effort = "high" };
        Assert.Null(await book.UndoAsync(made[0].Id)); Assert.NotNull(await book.UndoAsync(made[0].Id));
        Assert.NotNull(await book.UndoAsync(made[1].Id)); // người dùng đã sửa tiếp nên không ghi đè
        Assert.Null(await Book().UndoAsync(made[2].Id));
        Assert.Equal(("medium", "high"), (_catalog.Find("qa")!.Effort, _catalog.Find("dev")!.Effort)); Assert.Empty(Book().Rules);

        book.SetCharter("Công ty của tôi"); Assert.Equal("Công ty của tôi", Book().Charter);
        File.WriteAllText(BookFile, "hỏng"); Assert.Empty(Book().Changes); Assert.True(File.Exists(BookFile + ".bak"));
    }

    // ---- App tự cập nhật ----

    sealed class Web(Func<string, HttpContent?> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(f(r.RequestUri!.ToString()) is { } c ? new HttpResponseMessage(HttpStatusCode.OK) { Content = c } : new(HttpStatusCode.NotFound));
    }

    [Fact] public async Task App_updates_only_to_a_newer_verified_release()
    {
        var file = "bản mới"u8.ToArray();
        var (hash, tag, link) = (Convert.ToHexStringLower(SHA256.HashData(file)), "v1.2.0", "https://github.com/a/b/releases/download/v1.2.0/AITeam.exe");
        using var u = new Updater("a/b", new Web(url => url == "https://api.github.com/repos/a/b/releases/latest"
            ? new StringContent($$"""{"tag_name":"{{tag}}","assets":[{"name":"AITeam.exe","size":{{file.Length}},"digest":"sha256:{{hash}}","browser_download_url":"{{link}}"}]}""")
            : url == "https://github.com/a/b/releases/download/v1.2.0/AITeam.exe" ? new ByteArrayContent(file) : null));
        Assert.Null(await u.CheckAsync(new(1, 2, 0, 0))); Assert.Null(await u.CheckAsync(new(1, 10)));
        var found = (await u.CheckAsync(new(1, 1, 9, 0)))!;
        var fresh = await u.DownloadAsync(found, Path.Combine(_root, "tai"));

        var exe = Path.Combine(_root, "AITeam.exe");
        File.WriteAllText(exe, "bản cũ");
        Assert.False(Updater.Swap(exe));
        await Updater.StageAsync(exe, fresh, found.Sha256);
        Assert.True(Updater.Swap(exe));
        Assert.Equal(("bản mới", "bản cũ"), (File.ReadAllText(exe), File.ReadAllText(exe + ".old")));
        Updater.CleanUp(exe); Assert.False(File.Exists(exe + ".old"));

        await Assert.ThrowsAsync<InvalidDataException>(() => u.DownloadAsync(found with { Sha256 = new('0', 64) }, Path.Combine(_root, "tai2")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "tai2")));
        link = "https://example.com/AITeam.exe"; Assert.Null(await u.CheckAsync(new(1, 0)));
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
