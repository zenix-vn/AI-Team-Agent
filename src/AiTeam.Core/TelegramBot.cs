using System.Security.Cryptography;
using System.Threading.Channels;

namespace AiTeam.Core;

public record DeskProject(Guid Id, string Name);

/// <summary>Tình trạng app lúc này. Gate: mã của lần trình khách đang chờ, null nếu không chờ gì. Run: mã của lượt đang chạy.</summary>
public record DeskStatus(DeskProject? Project, string? Run, string? Gate, string Text, int Pending);

/// <summary>Những gì điều khiển được từ xa. Mọi hàm trả về null nếu xong, hoặc câu giải thích vì sao không làm được.</summary>
public interface IRemoteDesk
{
    Task<DeskStatus> StatusAsync();
    Task<IReadOnlyList<DeskProject>> ProjectsAsync();
    Task<string?> SelectAsync(Guid project);
    Task<string?> StartAsync(Guid project, string task);
    Task<string?> AnswerAsync(string gate, string? feedback);
    Task<string?> StopAsync(string run);
}

public enum BotState { Connecting, Online, Offline, Rejected, Busy }

/// <summary>
/// Bot Telegram của app: nhận việc, trình duyệt và báo tin. Chỉ nghe đúng một chủ đã ghép, trong chat riêng.
/// App tự hỏi Telegram có tin mới không, nên không cần mở cổng mạng nào.
/// </summary>
public sealed class TelegramBot(TelegramApi api, IRemoteDesk desk, long owner, Action<long, string>? paired = null, Action<BotState>? changed = null) : IDisposable
{
    /// <summary>Việc hoặc góp ý đã nhắn, chờ chủ bấm xác nhận. Gate khác null: góp ý cho lần trình đó.</summary>
    sealed record Draft(string Id, string Text, string? Gate, Guid Project, int Last, DateTimeOffset At);
    sealed record Out(long Chat, string Text, bool Markup, bool Silent, IReadOnlyList<TelegramButton[]>? Buttons, string? Picture);

    readonly CancellationTokenSource _stop = new();
    readonly Channel<Out> _out = Channel.CreateBounded<Out>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
    readonly DateTimeOffset _since = DateTimeOffset.UtcNow;
    long _owner = owner;
    string? _code;
    DateTimeOffset _codeEnds;
    volatile Draft? _draft;
    bool _toldLate;

    public string Name { get; private set; } = "";
    public BotState State { get; private set; } = BotState.Connecting;
    public bool Paired => Interlocked.Read(ref _owner) != 0;
    /// <summary>false: chỉ báo tin, không nhận lệnh nào từ Telegram.</summary>
    public bool Accepts { get; set; } = true;
    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(3);
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    static readonly (string, string)[] Commands =
        [("trangthai", "Công ty đang làm gì"), ("duan", "Chọn dự án"), ("dung", "Dừng lượt đang chạy"), ("huongdan", "Cách dùng")];

    const string Help = "Nhắn điều bạn muốn làm, ví dụ: “Thêm trang liên hệ có bản đồ”. Tôi sẽ hỏi lại trước khi giao cho công ty.\n\n" +
        "/trangthai xem công ty đang làm gì\n/duan chọn dự án\n/dung dừng lượt đang chạy\n\n" +
        "Khi công ty trình duyệt, bấm nút để đồng ý hoặc nhắn góp ý. Làm xong, bạn xem thay đổi rồi gộp vào dự án trên máy tính.\n\nMáy tính phải bật và AI Team phải đang mở.";

    public Task RunAsync() => Task.WhenAll(ListenAsync(), DeliverAsync());

    void Set(BotState state)
    {
        if (State == state) return;
        State = state;
        changed?.Invoke(state);
    }

    /// <summary>Mã ghép dùng một lần, có hạn 10 phút. Chủ mới thay chủ cũ.</summary>
    public string NewCode()
    {
        _codeEnds = Now() + TimeSpan.FromMinutes(10);
        return _code = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 10);
    }

    public void CancelCode() => _code = null;

    // ---- Gửi ----

    /// <summary>Gửi Markdown cho chủ. Chưa ghép thì bỏ qua.</summary>
    public void Say(string markdown, bool silent = false, IReadOnlyList<TelegramButton[]>? buttons = null, int pages = 3)
    {
        var chat = Interlocked.Read(ref _owner);
        if (chat == 0) return;
        var list = TelegramText.Pages(markdown, pages);
        for (var i = 0; i < list.Count; i++)
            // Tin dài gửi thành nhiều tin thì chỉ rung một lần, và nút nằm ở tin cuối.
            _out.Writer.TryWrite(new(chat, list[i], true, silent || i > 0, i == list.Count - 1 ? buttons : null, null));
    }

    /// <summary>Trình khách: hồ sơ, ảnh nếu có, rồi câu hỏi kèm nút duyệt.</summary>
    public void Present(CompanyBoard board, string gate, IEnumerable<(string File, string Caption)> pictures)
    {
        var chat = Interlocked.Read(ref _owner);
        if (chat == 0) return;
        Say(TelegramText.Dossier(board));
        foreach (var (file, caption) in pictures) _out.Writer.TryWrite(new(chat, caption, false, true, null, file));
        var (question, yes) = TelegramText.Ask(board.Stage);
        Say(Accepts ? question : "Công ty đang chờ bạn trả lời trên máy tính.", true, Accepts ? [[new(yes, "ok:" + gate)]] : null);
    }

    async Task DeliverAsync()
    {
        try
        {
            await foreach (var o in _out.Reader.ReadAllAsync(_stop.Token))
            {
                var item = o;
                while (true)
                {
                    try
                    {
                        if (item.Picture != null) await api.SendPictureAsync(item.Chat, item.Picture, item.Text, _stop.Token);
                        else await api.SendAsync(item.Chat, item.Text, item.Markup, item.Silent, item.Buttons, _stop.Token);
                        break;
                    }
                    // Mất mạng hoặc Telegram bận thì giữ tin lại để gửi sau; các lỗi khác thì bỏ tin này.
                    catch (TelegramException e) when (e.Code is 0 or 429 or >= 500) { await Task.Delay(e.RetryAfter > 0 ? TimeSpan.FromSeconds(e.RetryAfter) : Retry, _stop.Token); }
                    catch (TelegramException e) when (e.Code == 400 && item.Markup)
                    {
                        item = item with { Markup = false, Text = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(item.Text, "</?(b|i|code)>", "")) };
                    }
                    catch (Exception e) when (e is TelegramException or IOException or UnauthorizedAccessException) { break; }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    // ---- Nhận ----

    async Task ListenAsync()
    {
        var ct = _stop.Token;
        long offset = 0;
        var wait = Retry;
        try
        {
            while (true)
            {
                try
                {
                    if (Name == "")
                    {
                        Name = await api.NameAsync(ct);
                        try { await api.CommandsAsync(Commands, ct); }
                        catch (TelegramException) { }
                    }
                    // Lần đầu hỏi ngắn để biết ngay kết nối có thông không.
                    var updates = await api.UpdatesAsync(offset, State == BotState.Online ? 50 : 0, ct);
                    Set(BotState.Online);
                    wait = Retry;
                    foreach (var u in updates)
                    {
                        offset = u.Id + 1;
                        try { await HandleAsync(u, ct); }
                        catch (Exception e) when (e is not OperationCanceledException) { Say("Không làm được: " + e.Message); }
                    }
                }
                catch (TelegramException e) when (e.Code is 401 or 404) { Set(BotState.Rejected); return; }
                catch (TelegramException e)
                {
                    Set(e.Code == 409 ? BotState.Busy : BotState.Offline);
                    await Task.Delay(e.RetryAfter > 0 ? TimeSpan.FromSeconds(e.RetryAfter) : wait, ct);
                    wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, TimeSpan.FromMinutes(1).Ticks));
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    async Task HandleAsync(TelegramUpdate u, CancellationToken ct)
    {
        if (!u.Private) return;
        var text = u.Text.Trim();
        if (u.CallbackId == null && _code is { } code && Now() < _codeEnds && (text.StartsWith("/start ") ? text[7..].Trim() : text).Equals(code, StringComparison.OrdinalIgnoreCase))
        {
            _code = null;
            _draft = null;
            Interlocked.Exchange(ref _owner, u.UserId);
            paired?.Invoke(u.UserId, u.Name);
            Say("✅ Đã ghép với AI Team trên máy tính của bạn.\n\n" + (Accepts ? Help : "Bot sẽ báo tin cho bạn. Phần giao việc qua Telegram đang tắt."));
            return;
        }
        // Người lạ thì im lặng, để không lộ bot đang gắn với cái gì.
        if (u.UserId != Interlocked.Read(ref _owner) || u.UserId == 0) return;
        if (u.CallbackId is { } press)
        {
            var reply = Accepts ? await PressAsync(text) : "Giao việc qua Telegram đang tắt.";
            // Trả lời lỗi ở đây (nút quá cũ) không ảnh hưởng gì tới việc đã làm.
            try { await api.AnswerAsync(press, reply ?? "", ct); await api.ClearButtonsAsync(u.ChatId, u.MessageId, ct); }
            catch (TelegramException) { }
            if (reply != null) Say(reply);
            return;
        }
        // Telegram giữ tin tới 24 giờ. Tin nhắn lúc app chưa mở thì không tự làm, vì có thể không còn đúng ý.
        if (u.At is { } at && at < _since.AddSeconds(-30))
        {
            if (!_toldLate) Say("Lúc bạn nhắn thì AI Team chưa mở nên tôi chưa nhận tin đó. Còn cần thì bạn nhắn lại nhé.");
            _toldLate = true;
            return;
        }
        if (!Accepts) { Say("Giao việc qua Telegram đang tắt. Bật lại trong Cài đặt → Telegram trên máy tính."); return; }
        if (text == "") { Say("Hiện tôi chỉ đọc được tin nhắn chữ."); return; }
        var word = text.Split(' ', '\n', '@')[0].ToLowerInvariant();
        switch (word)
        {
            case "/start" or "/huongdan" or "/help": Say(Help); return;
            case "/trangthai": Say((await desk.StatusAsync()).Text); return;
            case "/duan": await AskProjectAsync(); return;
            case "/dung":
                var s = await desk.StatusAsync();
                if (s.Run == null) Say("Công ty đang rảnh, không có gì để dừng.");
                else Say("Dừng lượt đang chạy? Phần đã làm vẫn được giữ lại.", false, [[new("■ Dừng", "stop:" + s.Run), new("Để làm tiếp", "no:")]]);
                return;
        }
        if (word.StartsWith('/')) { Say("Tôi không biết lệnh này. Gõ /huongdan để xem cách dùng."); return; }
        await ReceiveAsync(text);
    }

    async Task ReceiveAsync(string text)
    {
        var s = await desk.StatusAsync();
        if (s.Run != null && s.Gate == null) { Say("Công ty đang bận nên chưa nhận thêm việc được. Gõ /trangthai để xem tiến độ, xong tôi sẽ báo."); return; }
        if (s.Gate != null && text.ToLowerInvariant().Trim('.', '!', ' ') is "ok" or "oke" or "okay" or "duyệt" or "duyet" or "đồng ý" or "dong y" or "được" or "nghiệm thu")
        {
            Say("Để chắc chắn, bạn bấm nút duyệt ở tin phía trên nhé.");
            return;
        }
        // Telegram tự cắt tin dài thành nhiều tin liền nhau; ghép lại thành một.
        var whole = _draft is { Last: >= 3500 } d && Now() - d.At < TimeSpan.FromSeconds(8) && d.Gate == s.Gate ? d.Text + "\n" + text : text;
        _draft = new(NewId(), whole, s.Gate, s.Project?.Id ?? Guid.Empty, text.Length, Now());
        await ConfirmAsync(s);
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..12];
    static string Quote(string text) => text.Length > 600 ? text[..600] + "…" : text;

    async Task ConfirmAsync(DeskStatus s)
    {
        if (_draft is not { } d) return;
        if (d.Gate != null)
        {
            Say($"**Gửi góp ý này cho công ty?**\n{Quote(d.Text)}", false, [[new("Gửi góp ý", "send:" + d.Id), new("Huỷ", "no:" + d.Id)]]);
            return;
        }
        if (s.Project == null) { await AskProjectAsync(); return; }
        Say($"**Giao việc này cho công ty?**\nDự án: **{s.Project.Name}**\n\n{Quote(d.Text)}" +
            (s.Pending > 0 ? $"\n\nDự án đang có {s.Pending} file thay đổi chưa gộp, công ty sẽ làm tiếp trên đó." : ""), false,
            [[new("▶ Giao việc", "send:" + d.Id)], [new("Đổi dự án", "projects:"), new("Huỷ", "no:" + d.Id)]]);
    }

    /// <summary>App đề nghị một việc làm tiếp; chủ bấm nút mới giao.</summary>
    public void Offer(string task, DeskStatus s)
    {
        if (!Accepts || !Paired) return;
        _draft = new(NewId(), task, null, s.Project?.Id ?? Guid.Empty, 0, Now());
        _ = ConfirmAsync(s);
    }

    async Task AskProjectAsync()
    {
        var list = await desk.ProjectsAsync();
        if (list.Count == 0) { Say("Chưa có dự án nào. Hãy thêm dự án trên máy tính trước."); return; }
        var now = (await desk.StatusAsync()).Project;
        Say("Chọn dự án:" + (now == null ? "" : $" (đang mở **{now.Name}**)"), false,
            list.Take(20).Select(p => new TelegramButton[] { new((p.Id == now?.Id ? "● " : "") + p.Name, "p:" + p.Id.ToString("N")) }).ToList());
    }

    /// <summary>Trả về câu cần nói với chủ, null nếu đã tự gửi tin khác.</summary>
    async Task<string?> PressAsync(string data)
    {
        var (kind, value) = data.Split(':', 2) is [var k, var v] ? (k, v) : (data, "");
        switch (kind)
        {
            case "ok":
                return await desk.AnswerAsync(value, null) ?? "Đã duyệt, công ty làm tiếp.";
            case "send" when _draft is { } d && d.Id == value:
                if (d.Gate != null)
                {
                    _draft = null;
                    return await desk.AnswerAsync(d.Gate, d.Text) ?? "Đã gửi góp ý. Công ty sẽ sửa rồi trình lại.";
                }
                var s = await desk.StatusAsync();
                // Trên máy vừa mở dự án khác: hỏi lại cho đúng dự án thay vì giao nhầm.
                if (s.Project?.Id != d.Project)
                {
                    _draft = d with { Id = NewId(), Project = s.Project?.Id ?? Guid.Empty };
                    await ConfirmAsync(s);
                    return null;
                }
                if (await desk.StartAsync(d.Project, d.Text) is { } error) return error;
                _draft = null;
                return "Đã giao việc. Tôi sẽ báo khi cần bạn duyệt hoặc khi làm xong.";
            case "send": return "Nút này đã cũ. Bạn nhắn lại nội dung nhé.";
            case "no":
                if (_draft?.Id != value) return "Đã bỏ qua.";
                _draft = null;
                return "Đã huỷ.";
            case "projects": await AskProjectAsync(); return null;
            case "p" when Guid.TryParse(value, out var id):
                if (await desk.SelectAsync(id) is { } problem) return problem;
                var now = await desk.StatusAsync();
                if (_draft is { Gate: null } waiting)
                {
                    _draft = waiting with { Id = NewId(), Project = id };
                    await ConfirmAsync(now);
                    return null;
                }
                return $"Đã mở dự án **{now.Project?.Name}**. Nhắn việc cần làm để giao.";
            case "stop": return await desk.StopAsync(value) ?? "Đang dừng…";
            default: return "Nút này không còn dùng được.";
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        api.Dispose();
    }
}
