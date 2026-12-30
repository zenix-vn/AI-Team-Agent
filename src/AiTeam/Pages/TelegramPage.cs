using AiTeam.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace AiTeam;

/// <summary>Nối bot Telegram với app: gửi thông báo, nhận việc và câu trả lời, và trang cài đặt của nó.</summary>
public partial class MainWindow : IRemoteDesk
{
    const int TelegramCategory = 3;
    volatile TelegramBot? _bot;
    string? _code;
    // Mã của lượt đang chạy, của lần trình khách đang chờ, và của lần trình vừa được trả lời từ Telegram.
    volatile string? _run, _gate, _answered;

    static byte[] Salt => "AITeam.Telegram"u8.ToArray();

    /// <summary>Tuỳ chọn: máy chủ Bot API tự dựng, hoặc máy chủ giả khi kiểm thử.</summary>
    static TelegramApi Connect(string token) => Environment.GetEnvironmentVariable("AITEAM_TELEGRAM_API") is { Length: > 0 } server ? new(token, server: server) : new(token);

    void StartTelegram()
    {
        if (_s.TelegramToken == "") return;
        string token;
        try { token = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(_s.TelegramToken), Salt, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            // Dữ liệu chép từ máy hoặc tài khoản khác sang thì không đọc được, phải nhập lại token.
            (_s.TelegramToken, _s.TelegramOwner, _s.TelegramOwnerName) = ("", 0, "");
            return;
        }
        StartTelegram(Connect(token));
    }

    void StartTelegram(TelegramApi api)
    {
        TelegramBot? bot = null;
        bot = new TelegramBot(api, this, _s.TelegramOwner,
            (id, name) => Dispatcher.BeginInvoke(() =>
            {
                if (_bot != bot) return;
                (_s.TelegramOwner, _s.TelegramOwnerName, _code) = (id, name, null);
                PersistSettings();
                RenderTelegram();
            }),
            _ => Dispatcher.BeginInvoke(() => { if (_bot == bot) RenderTelegram(); })) { Accepts = _s.TelegramTasks };
        _bot = bot;
        _ = Task.Run(bot.RunAsync);
    }

    // ---- Gửi thông báo ----

    void ReportStep(CompanyBoard? old, CompanyBoard now)
    {
        if (_bot is { } bot && (_s.TelegramSteps || old?.PausedUntil != now.PausedUntil) && TelegramText.Step(old, now) is { } text) bot.Say(text, silent: true);
    }

    void ReportResult(string result, string summary, string? answers, string? next, double? usd)
    {
        if (_bot is not { } bot) return;
        var changed = _pending == null ? 0 : ChangeList.Items.Count;
        var mark = result switch { "Đạt" or "Xong" => "✅", "Đã dừng" => "■", "Lỗi" or "Thất bại" => "❌", _ => "⚠️" };
        bot.Say((answers ?? "") + $"# {mark} {result}{(Desk() is { } project ? ": " + project.Name : "")}\n{(summary == "" ? StatusText.Text : summary)}\n\n" +
            $"Thời gian {_elapsed.Elapsed:h\\:mm\\:ss}" + (usd is { } cost ? $", ước tính {Price(cost)} theo giá API" : "") + "." +
            (changed > 0 ? $"\n{changed} file thay đổi đang chờ bạn xem và gộp trên máy tính." : ""), pages: 5);
        if (next is { Length: > 0 } && Desk() is { } same) bot.Offer("Làm tiếp phần giám đốc còn yêu cầu sửa:\n\n" + next, new(same, null, null, "", changed));
    }

    DeskProject? Desk() => Current == "" ? null : _projects.Load().FirstOrDefault(p => SamePath(p.Path, Current)) is { } p ? new(p.Id, p.Name) : null;

    // ---- Nhận lệnh. Bot gọi từ luồng nền, mọi việc chạy trên luồng giao diện ----

    Task<T> OnScreen<T>(Func<Task<T>> work) => Dispatcher.InvokeAsync(work).Task.Unwrap();

    Task<DeskStatus> IRemoteDesk.StatusAsync() => OnScreen(() =>
    {
        var project = Desk();
        var pending = _pending == null ? 0 : ChangeList.Items.Count;
        var text = new StringBuilder(project == null ? "Chưa mở dự án nào.\n" : $"Dự án: **{project.Name}**\n");
        if (_run == null) text.Append(pending > 0 ? $"Công ty đang rảnh. Có {pending} file thay đổi chờ bạn gộp trên máy tính." : "Công ty đang rảnh. Nhắn việc cần làm để giao.");
        else
        {
            if (_office.IsEnabled && _board is { } b)
            {
                text.Append($"{StageNames.FirstOrDefault(x => x.Stage == Shown(b.Stage)).Name}, {b.Percent}%\n");
                foreach (var j in b.Jobs.Where(j => j.Active).Take(8)) text.Append($"• {j.Person} ({j.Role}): {j.Title}\n");
                if (b.PausedUntil is { } open) text.Append($"Công ty đang nghỉ, mở lại khoảng {_leaves.Clock(open)}\n");
            }
            else text.Append("Nhóm AI đang làm việc.\n");
            text.Append($"Đã chạy {_elapsed.Elapsed:h\\:mm\\:ss}.");
            if (_gate != null) text.Append("\n\n**Đang chờ bạn duyệt.** Bấm nút ở tin trình duyệt gần nhất, hoặc nhắn góp ý.");
        }
        return Task.FromResult(new DeskStatus(project, _run, _gate, text.ToString(), pending));
    });

    Task<IReadOnlyList<DeskProject>> IRemoteDesk.ProjectsAsync() => OnScreen(() => Task.FromResult<IReadOnlyList<DeskProject>>(
        _projects.Load().Where(p => Directory.Exists(p.Path)).OrderByDescending(p => p.Pinned).ThenByDescending(p => p.LastOpened).Select(p => new DeskProject(p.Id, p.Name)).ToList()));

    /// <summary>Vừa mở app hoặc vừa đổi dự án thì chờ một chút cho xong.</summary>
    async Task<bool> Ready(Func<bool> ok)
    {
        for (var i = 0; i < 100 && !ok(); i++)
        {
            if (_cts != null) return false;
            await Task.Delay(200);
        }
        return ok();
    }

    Task<string?> IRemoteDesk.SelectAsync(Guid id) => OnScreen<string?>(async () =>
    {
        if (!await Ready(() => Idle)) return "Công ty đang bận nên chưa đổi dự án được.";
        if (_projects.Load().FirstOrDefault(p => p.Id == id) is not { } project) return "Dự án này không còn trong danh sách.";
        SelectProject(project.Path);
        await Ready(() => Idle);
        return null;
    });

    Task<string?> IRemoteDesk.StartAsync(Guid id, string task) => OnScreen<string?>(async () =>
    {
        if (!await Ready(() => RunButton.IsEnabled)) return "Công ty đang bận nên chưa nhận việc được.";
        if (Desk()?.Id != id) return "Trên máy tính vừa mở dự án khác. Gõ /duan để chọn lại rồi giao việc.";
        // Không có Git thì AI sửa thẳng vào thư mục và không hoàn tác được, phải xác nhận trên máy.
        var folder = Current;
        if (_pending == null && !await Task.Run(() => Workspace.CanIsolateAsync(folder)))
            return "Dự án này chưa có Git (hoặc chưa có commit nào) nên app không hoàn tác được. Hãy giao việc này trên máy tính.";
        if (!RunButton.IsEnabled || Current != folder) return "Công ty đang bận nên chưa nhận việc được.";
        _ = RunTaskAsync(task, remote: true);
        return _run == null ? StatusText.Text : null;
    });

    Task<string?> IRemoteDesk.AnswerAsync(string gate, string? feedback) => OnScreen(() =>
    {
        if (gate != _gate || _approval is not { } waiting) return Task.FromResult<string?>("Lần trình này đã được trả lời hoặc đã dừng.");
        _answered = gate;
        waiting.TrySetResult(feedback);
        return Task.FromResult<string?>(null);
    });

    Task<string?> IRemoteDesk.StopAsync(string run) => OnScreen(() =>
    {
        if (run != _run || _cts is not { IsCancellationRequested: false }) return Task.FromResult<string?>("Lượt này đã kết thúc rồi.");
        Stop_Click(this, new());
        return Task.FromResult<string?>(null);
    });

    // ---- Cài đặt ----

    void RenderTelegram()
    {
        if (SettingsHost.IsVisible && _category == TelegramCategory) _preferences.Content = Ui.Scroll(TelegramPreferences());
    }

    CheckBox Switch(bool on, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Style = (Style)SettingsHost.Resources["ParticipationSwitch"] };
        box.Click += (_, _) => Guard(() => { changed(box.IsChecked == true); PersistSettings(); });
        return box;
    }

    FrameworkElement TelegramPreferences()
    {
        const string privacy = "Nội dung hồ sơ, ảnh giao diện và kết quả sẽ đi qua máy chủ Telegram. Máy tính phải bật và AI Team phải đang mở thì bot mới trả lời.";
        var heading = Ui.Stack(4, Ui.Heading("Telegram", 21), Ui.Muted("Nhận thông báo, giao việc và duyệt từng bước ngay trên điện thoại.", 14));
        if (_bot is not { } bot) return Ui.Stack(12, heading, TokenCard(), Ui.Muted(privacy));

        var (state, brush) = bot.State switch
        {
            BotState.Online => ("Đã kết nối", "ReadyBrush"), BotState.Connecting => ("Đang mở…", "MutedBrush"),
            BotState.Rejected => ("Token không còn dùng được", "DangerBrush"),
            BotState.Busy => ("Bot đang được chương trình khác dùng", "WarningBrush"), _ => ("Mất mạng, đang thử lại", "WarningBrush")
        };
        var name = bot.Name == "" ? "Bot của bạn" : "@" + bot.Name;
        var disconnect = Ui.Button("Ngắt kết nối", () =>
        {
            if (!Confirm($"Ngắt {name} khỏi AI Team? Token sẽ bị xoá khỏi máy này. Bot trên Telegram vẫn còn.")) return;
            _bot = null;
            bot.Dispose();
            (_s.TelegramToken, _s.TelegramOwner, _s.TelegramOwnerName, _code) = ("", 0, "", null);
            PersistSettings();
            RenderTelegram();
        });
        var card = Ui.Card(Ui.Split(Ui.Stack(6, Ui.Text(name, 18, true), Ui.Badge(state, brush)), disconnect));
        if (bot.State == BotState.Rejected) return Ui.Stack(12, heading, card, Ui.Muted("Token đã bị thu hồi hoặc nhập sai. Hãy ngắt kết nối rồi nhập token mới từ @BotFather."));
        if (!bot.Paired || _code != null) return Ui.Stack(12, heading, card, PairCard(bot), Ui.Muted(privacy));

        var tasks = Switch(_s.TelegramTasks, on => _s.TelegramTasks = bot.Accepts = on);
        var steps = Switch(_s.TelegramSteps, on => _s.TelegramSteps = on);
        var test = Ui.Button("Gửi tin thử", () => bot.Say("👋 AI Team đang kết nối với bạn."));
        var again = Ui.Button("Ghép tài khoản khác", () => { _code = bot.NewCode(); RenderTelegram(); });
        return Ui.Stack(12, heading, card,
            Ui.Card(Ui.Split(Ui.Stack(4, Ui.Text("Tài khoản được phép", 15, true), Ui.Muted((_s.TelegramOwnerName == "" ? "Đã ghép" : _s.TelegramOwnerName) + ". Tin nhắn của người khác bị bỏ qua.")), Ui.Row(8, test, again))),
            Setting("Giao việc và duyệt qua Telegram", "Tắt thì bot chỉ báo tin, không nhận lệnh nào. Gộp code vào dự án luôn phải làm trên máy tính.", tasks),
            Setting("Báo từng bước", "Báo khi công ty chuyển bước, không rung điện thoại. Tin chờ duyệt và kết quả thì luôn gửi.", steps),
            Ui.Muted(privacy));
    }

    FrameworkElement TokenCard()
    {
        var token = new PasswordBox();
        System.Windows.Automation.AutomationProperties.SetAutomationId(token, "TelegramToken");
        var error = Ui.Text("", 13.5, false, "DangerBrush");
        error.Visibility = Visibility.Collapsed;
        Button connect = null!;
        async void Try()
        {
            var value = token.Password.Trim();
            connect.IsEnabled = false;
            var problem = !TelegramApi.LooksValid(value) ? "Token chưa đúng dạng. Token có dạng 123456789:AA… và do @BotFather gửi cho bạn." : null;
            if (problem == null)
            {
                var api = Connect(value);
                try
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    await api.NameAsync(limit.Token);
                    (_s.TelegramToken, _s.TelegramOwner, _s.TelegramOwnerName) =
                        (Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Salt, DataProtectionScope.CurrentUser)), 0, "");
                    PersistSettings();
                    StartTelegram(api);
                    _code = _bot!.NewCode();
                    RenderTelegram();
                    return;
                }
                catch (Exception e) when (e is TelegramException or OperationCanceledException or CryptographicException)
                {
                    api.Dispose();
                    problem = e is TelegramException { Code: 401 or 404 } ? "Telegram không nhận token này. Hãy sao chép lại từ @BotFather." : "Không liên lạc được với Telegram. Hãy kiểm tra mạng rồi thử lại.";
                }
            }
            error.Text = problem;
            error.Visibility = Visibility.Visible;
            connect.IsEnabled = true;
        }
        connect = Ui.Primary("Kết nối", Try);
        System.Windows.Automation.AutomationProperties.SetAutomationId(connect, "TelegramConnect");
        token.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter && connect.IsEnabled) Try(); };
        return Ui.Card("Kết nối bot của bạn", Ui.Stack(12,
            Ui.Split(Ui.Text("1. Mở @BotFather trên Telegram. Chưa có bot thì gửi /newbot; có rồi thì gửi /mybots, chọn bot, bấm API Token."), Ui.Button("Mở BotFather", () => OpenLocation("https://t.me/BotFather"))),
            Ui.Text("2. Sao chép token BotFather đưa ra rồi dán vào đây:"),
            Ui.Split(token, connect), error,
            Ui.Muted("Token như mật khẩu của bot, đừng gửi cho ai. App mã hoá token bằng tài khoản Windows của bạn.")));
    }

    FrameworkElement PairCard(TelegramBot bot)
    {
        var code = _code ??= bot.NewCode();
        var shown = new TextBox { Text = code, IsReadOnly = true, FontSize = 22, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220 };
        System.Windows.Automation.AutomationProperties.SetName(shown, "Mã ghép");
        System.Windows.Automation.AutomationProperties.SetAutomationId(shown, "TelegramCode");
        var name = bot.Name == "" ? "bot của bạn" : "@" + bot.Name;
        return Ui.Card("Ghép với tài khoản Telegram của bạn", Ui.Stack(12,
            Ui.Text($"Trên điện thoại: mở {name}, bấm Bắt đầu rồi gửi mã này. Mã dùng một lần, có hạn 10 phút."), shown,
            Ui.Row(8, bot.Name == "" ? null : Ui.Primary("Mở Telegram trên máy này", () => OpenLocation($"https://t.me/{bot.Name}?start={code}")),
                Ui.Button("Tạo mã mới", () => { _code = bot.NewCode(); RenderTelegram(); }),
                bot.Paired ? Ui.Button("Huỷ", () => { _code = null; bot.CancelCode(); RenderTelegram(); }) : null)));
    }
}
