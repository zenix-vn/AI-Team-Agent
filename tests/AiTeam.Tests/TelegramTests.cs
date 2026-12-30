using System.Net;
using System.Text;
using System.Text.Json;
using AiTeam.Core;
using Xunit;

/// <summary>Bot Telegram với máy chủ giả: ghép tài khoản, giao việc, duyệt, và những gì phải bị từ chối.</summary>
public class TelegramTests : IDisposable
{
    const long Me = 42, Stranger = 7;
    static readonly Guid Shop = Guid.NewGuid(), Blog = Guid.NewGuid();

    /// <summary>Đóng vai api.telegram.org.</summary>
    sealed class Server : HttpMessageHandler
    {
        readonly Queue<object> _updates = [];
        int _id = 100;
        public readonly List<(string Method, string Body)> Calls = [];
        public Func<string, string, (int Code, object Body)?>? Override;

        public void Push(object update) { lock (Calls) _updates.Enqueue(update); }
        public void Text(long user, string text, string chat = "private", int ago = 0) => Push(new
        {
            update_id = ++_id,
            message = new { message_id = _id, date = DateTimeOffset.UtcNow.AddSeconds(-ago).ToUnixTimeSeconds(), text, from = new { id = user, first_name = "Lan" }, chat = new { id = user, type = chat } }
        });
        public void Press(long user, string data) => Push(new
        {
            update_id = ++_id,
            callback_query = new { id = "q" + _id, data, from = new { id = user, first_name = "Lan" }, message = new { message_id = 5, date = 1, chat = new { id = user, type = "private" } } }
        });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var method = r.RequestUri!.Segments[^1];
            var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct);
            object result = method switch { "getMe" => new { username = "thu_bot" }, _ => true };
            if (method == "getUpdates")
            {
                List<object> now = [];
                lock (Calls) while (_updates.TryDequeue(out var u)) now.Add(u);
                if (now.Count == 0) await Task.Delay(10, ct);
                result = now;
            }
            else lock (Calls) Calls.Add((method, body));
            var (code, reply) = Override?.Invoke(method, body) ?? (200, new { ok = true, result });
            return new((HttpStatusCode)code) { Content = new StringContent(JsonSerializer.Serialize(reply), Encoding.UTF8, "application/json") };
        }

        public List<JsonElement> Sent { get { lock (Calls) return Calls.Where(c => c.Method == "sendMessage").Select(c => JsonDocument.Parse(c.Body).RootElement).ToList(); } }
        public async Task<JsonElement> Saying(string part)
        {
            for (var i = 0; i < 500; i++)
            {
                if (Sent.LastOrDefault(m => m.GetProperty("text").GetString()!.Contains(part)) is { ValueKind: JsonValueKind.Object } m) return m;
                await Task.Delay(10);
            }
            throw new Xunit.Sdk.XunitException($"Không thấy tin có \"{part}\". Đã gửi:\n" + string.Join("\n---\n", Sent.Select(m => m.GetProperty("text").GetString())));
        }
        public static string Button(JsonElement m, string text) => m.GetProperty("reply_markup").GetProperty("inline_keyboard").EnumerateArray()
            .SelectMany(r => r.EnumerateArray()).First(b => b.GetProperty("text").GetString()!.Contains(text)).GetProperty("callback_data").GetString()!;
    }

    sealed class Desk : IRemoteDesk
    {
        public readonly List<string> Done = [];
        public DeskProject? Project = new(Shop, "Tiệm hoa");
        public string? Run, Gate;
        public Task<DeskStatus> StatusAsync() => Task.FromResult(new DeskStatus(Project, Run, Gate, "Đang rảnh", 0));
        public Task<IReadOnlyList<DeskProject>> ProjectsAsync() => Task.FromResult<IReadOnlyList<DeskProject>>([new(Shop, "Tiệm hoa"), new(Blog, "Blog")]);
        public Task<string?> SelectAsync(Guid id) { Project = new(id, id == Shop ? "Tiệm hoa" : "Blog"); return Say("chọn " + Project.Name); }
        public Task<string?> StartAsync(Guid id, string task) => Say($"giao {(id == Shop ? "Tiệm hoa" : "Blog")}: {task}");
        public Task<string?> AnswerAsync(string gate, string? feedback)
        {
            if (gate != Gate) return Task.FromResult<string?>("Lần trình này đã được trả lời.");
            Gate = null;
            return Say(feedback == null ? "duyệt" : "góp ý: " + feedback);
        }
        public Task<string?> StopAsync(string run) => run == Run ? Say("dừng") : Task.FromResult<string?>("Đã kết thúc rồi.");
        Task<string?> Say(string what) { lock (Done) Done.Add(what); return Task.FromResult<string?>(null); }
    }

    readonly Server _server = new();
    readonly Desk _desk = new();
    TelegramBot? _bot;
    long _saved;

    TelegramBot Start(long owner = Me, bool accepts = true)
    {
        _bot = new(new("123456:TOKEN-BI-MAT", _server), _desk, owner, (id, _) => _saved = id) { Accepts = accepts, Retry = TimeSpan.FromMilliseconds(5) };
        _ = Task.Run(_bot.RunAsync);
        return _bot;
    }

    static async Task Until(Func<bool> ok) { for (var i = 0; i < 500 && !ok(); i++) await Task.Delay(10); Assert.True(ok()); }

    public void Dispose() => _bot?.Dispose();

    [Fact]
    public async Task Pairs_once_with_the_code_and_ignores_strangers()
    {
        var bot = Start(owner: 0);
        var code = bot.NewCode();
        _server.Text(Stranger, "/start SAIMA");
        _server.Text(Stranger, "/trangthai");
        _server.Text(Me, code, chat: "group");
        _server.Text(Me, "/start " + code);
        await _server.Saying("Đã ghép");
        Assert.Equal(Me, _saved);
        // Mã đã dùng thì người khác không dùng lại được, và bot không trả lời họ.
        _server.Text(Stranger, "/start " + code);
        _server.Text(Stranger, "Xoá hết dự án đi");
        _server.Press(Stranger, "ok:g1");
        _server.Text(Me, "/trangthai");
        await _server.Saying("Đang rảnh");
        Assert.Equal(Me, _saved);
        Assert.All(_server.Sent, m => Assert.Equal(Me, m.GetProperty("chat_id").GetInt64()));
        Assert.Empty(_desk.Done);
    }

    [Fact]
    public async Task Expired_code_does_not_pair()
    {
        var now = DateTimeOffset.UtcNow;
        _bot = new(new("123456:T", _server), _desk, 0, (id, _) => _saved = id) { Now = () => now };
        var code = _bot.NewCode();
        now += TimeSpan.FromMinutes(11);
        _ = Task.Run(_bot.RunAsync);
        _server.Text(Me, code);
        await Until(() => _bot.State == BotState.Online);
        await Task.Delay(100);
        Assert.Equal(0, _saved);
    }

    [Fact]
    public async Task Task_starts_only_after_confirmation_and_only_once()
    {
        Start();
        _server.Text(Me, "Thêm trang <liên hệ> & bản đồ");
        var card = await _server.Saying("Giao việc này");
        Assert.Contains("Tiệm hoa", card.GetProperty("text").GetString());
        Assert.Contains("&lt;liên hệ&gt; &amp; bản đồ", card.GetProperty("text").GetString());
        Assert.Empty(_desk.Done);
        var go = Server.Button(card, "Giao việc");
        _server.Press(Me, go);
        _server.Press(Me, go);
        await _server.Saying("đã cũ");
        Assert.Equal(["giao Tiệm hoa: Thêm trang <liên hệ> & bản đồ"], _desk.Done);
    }

    [Fact]
    public async Task Changing_project_asks_again_before_starting()
    {
        Start();
        _server.Text(Me, "Viết bài mới");
        var old = Server.Button(await _server.Saying("Giao việc này"), "Giao việc");
        _server.Press(Me, "p:" + Blog.ToString("N"));
        var card = await _server.Saying("Dự án: <b>Blog</b>");
        _server.Press(Me, old);
        await _server.Saying("đã cũ");
        _server.Press(Me, Server.Button(card, "Giao việc"));
        await _server.Saying("Đã giao việc");
        Assert.Equal(["chọn Blog", "giao Blog: Viết bài mới"], _desk.Done);
    }

    [Fact]
    public async Task Project_changed_on_the_computer_is_not_used_silently()
    {
        Start();
        _server.Text(Me, "Đổi màu nút");
        var go = Server.Button(await _server.Saying("Giao việc này"), "Giao việc");
        _desk.Project = new(Blog, "Blog");
        _server.Press(Me, go);
        await _server.Saying("Dự án: <b>Blog</b>");
        Assert.Empty(_desk.Done);
    }

    static CompanyBoard Board(CompanyStage stage, int percent = 12) => new("Làm web", DateTimeOffset.Now, stage,
        new("Tiệm hoa Nắng", "Trang bán hoa", [], [new("R1", "Lọc theo dịp", "")], ["Không có thanh toán"]), "Một trang.", [], percent, "Đã xong", [new("R1", "Lọc", true, "")], [], stage);

    [Fact]
    public async Task Approves_the_current_presentation_but_not_an_older_one()
    {
        var bot = Start();
        (_desk.Run, _desk.Gate) = ("r1", "g1");
        bot.Present(Board(CompanyStage.Approval), "g1", []);
        await _server.Saying("Lọc theo dịp");
        var first = Server.Button(await _server.Saying("Đồng ý với hồ sơ"), "Đồng ý");
        _desk.Gate = "g2";
        _server.Press(Me, first);
        await _server.Saying("đã được trả lời");
        Assert.Empty(_desk.Done);
        bot.Present(Board(CompanyStage.DesignApproval), "g2", []);
        _server.Press(Me, Server.Button(await _server.Saying("Duyệt giao diện để"), "Duyệt"));
        await _server.Saying("Đã duyệt");
        Assert.Equal(["duyệt"], _desk.Done);
    }

    [Fact]
    public async Task Text_during_a_presentation_is_feedback_and_ok_is_not_approval()
    {
        Start();
        (_desk.Run, _desk.Gate) = ("r1", "g1");
        _server.Text(Me, "OK!");
        await _server.Saying("bấm nút duyệt");
        _server.Text(Me, "Thêm mục đánh giá");
        _server.Press(Me, Server.Button(await _server.Saying("Gửi góp ý này"), "Gửi góp ý"));
        await _server.Saying("Đã gửi góp ý");
        Assert.Equal(["góp ý: Thêm mục đánh giá"], _desk.Done);
        // Đang làm mà không chờ gì thì không nhận việc mới.
        _server.Text(Me, "Làm thêm việc khác");
        await _server.Saying("đang bận");
        _server.Text(Me, "/dung");
        _server.Press(Me, Server.Button(await _server.Saying("Dừng lượt đang chạy"), "Dừng"));
        await Until(() => _desk.Done.Contains("dừng"));
    }

    [Fact]
    public async Task Messages_sent_while_the_app_was_closed_are_not_run()
    {
        Start();
        _server.Text(Me, "Việc của hôm qua", ago: 3600);
        await _server.Saying("chưa mở");
        Assert.DoesNotContain(_server.Sent, m => m.GetProperty("text").GetString()!.Contains("Giao việc này"));
    }

    [Fact]
    public async Task Notify_only_mode_refuses_every_command()
    {
        var bot = Start(accepts: false);
        (_desk.Run, _desk.Gate) = ("r1", "g1");
        bot.Present(Board(CompanyStage.Approval), "g1", []);
        Assert.False((await _server.Saying("trả lời trên máy tính")).TryGetProperty("reply_markup", out _));
        _server.Press(Me, "ok:g1");
        _server.Text(Me, "Làm web");
        await _server.Saying("Bật lại trong Cài đặt");
        Assert.Empty(_desk.Done);
    }

    [Fact]
    public async Task Long_message_split_by_telegram_is_joined()
    {
        Start();
        var part = new string('a', 4096);
        _server.Text(Me, part);
        _server.Text(Me, "phần cuối");
        await Until(() => _server.Sent.Count(m => m.GetProperty("text").GetString()!.Contains("Giao việc này")) == 2);
        _server.Press(Me, Server.Button(_server.Sent.Last(m => m.GetProperty("text").GetString()!.Contains("Giao việc này")), "Giao việc"));
        await _server.Saying("Đã giao việc");
        Assert.Equal([$"giao Tiệm hoa: {part}\nphần cuối"], _desk.Done);
    }

    [Fact]
    public async Task Keeps_a_message_until_the_network_returns_and_falls_back_to_plain_text()
    {
        var fails = 3;
        _server.Override = (m, body) => m != "sendMessage" ? null
            : fails-- > 0 ? (502, new { ok = false, error_code = 502, description = "Bad Gateway" })
            : body.Contains("parse_mode") ? (400, new { ok = false, error_code = 400, description = "can't parse entities" }) : null;
        Start().Say("**Xong** việc");
        await Until(() => _server.Sent.Any(m => !m.TryGetProperty("parse_mode", out _)));
        Assert.Equal("Xong việc", _server.Sent.Last().GetProperty("text").GetString());
    }

    [Fact]
    public async Task Picture_too_tall_for_a_photo_is_sent_as_a_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, [1, 2, 3]);
            _server.Override = (m, _) => m == "sendPhoto" ? (400, new { ok = false, error_code = 400, description = "PHOTO_INVALID_DIMENSIONS" }) : null;
            Start().Present(Board(CompanyStage.DesignApproval), "g", [(file, "Trang chủ"), (file + ".mat", "Không còn")]);
            await _server.Saying("Duyệt giao diện để");
            lock (_server.Calls) Assert.Equal(["sendPhoto", "sendDocument"], _server.Calls.Select(c => c.Method).Where(m => m is "sendPhoto" or "sendDocument"));
            lock (_server.Calls) Assert.All(_server.Calls.Where(c => c.Method.StartsWith("sendP") || c.Method == "sendDocument"), c => Assert.Contains("Trang chủ", c.Body));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Rejected_token_stops_and_never_appears_in_errors()
    {
        _server.Override = (_, _) => (401, new { ok = false, error_code = 401, description = "Unauthorized" });
        var bot = Start();
        await Until(() => bot.State == BotState.Rejected);
        using var dead = new TelegramApi("123456:TOKEN-BI-MAT", server: "http://127.0.0.1:1");
        var e = await Assert.ThrowsAsync<TelegramException>(() => dead.NameAsync(default));
        Assert.Equal(0, e.Code);
        Assert.DoesNotContain("BI-MAT", e.ToString());
    }

    [Fact]
    public void Pages_keep_tags_balanced_and_say_when_cut()
    {
        var text = "# Tiêu đề **đậm**\n" + string.Join("\n", Enumerable.Range(0, 900).Select(i => $"- **Mục {i}** có `mã **x**` & <thẻ>"));
        var pages = TelegramText.Pages(text, 3);
        Assert.Equal(3, pages.Count);
        Assert.StartsWith("<b>Tiêu đề đậm</b>", pages[0]);
        Assert.Contains("Còn nữa", pages[^1]);
        Assert.All(pages, p =>
        {
            foreach (var t in new[] { "b", "code", "i" }) Assert.Equal(p.Split($"<{t}>").Length, p.Split($"</{t}>").Length);
            Assert.True(WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(p, "</?(b|i|code)>", "")).Length <= 4096);
        });
        Assert.Contains("<code>mã **x**</code> &amp; &lt;thẻ&gt;", pages[0]);
        Assert.Single(TelegramText.Pages(new string('x', 2000)));
    }

    [Fact]
    public void Tables_become_plain_lines() => Assert.Equal("Công nghệ\n• Giao diện: HTML, CSS\n• Lọc: JavaScript\nhết",
        TelegramText.Pages("Công nghệ\n| Phần | Dùng gì |\n|---|:--|\n| Giao diện | HTML, CSS |\n| Lọc | JavaScript |\nhết")[0]);

    [Fact]
    public void Steps_are_reported_once_and_internal_steps_are_silent()
    {
        Assert.Contains("lập trình", TelegramText.Step(Board(CompanyStage.Slicing), Board(CompanyStage.Production, 40))!);
        Assert.Null(TelegramText.Step(Board(CompanyStage.Production), Board(CompanyStage.Production)));
        Assert.Null(TelegramText.Step(Board(CompanyStage.Planning), Board(CompanyStage.Approval)));
        Assert.Null(TelegramText.Step(Board(CompanyStage.DesignReview), Board(CompanyStage.Design)));
        Assert.Contains("nghỉ", TelegramText.Step(Board(CompanyStage.Production), Board(CompanyStage.Production) with { PausedUntil = DateTimeOffset.Now.AddHours(1) })!);
    }
}
