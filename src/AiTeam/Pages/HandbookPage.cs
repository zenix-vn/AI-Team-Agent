using AiTeam.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AiTeam;

/// <summary>Sổ tay công ty: bản sắc, kinh nghiệm, những lần công ty tự thay đổi và kết quả các dự án.</summary>
public partial class MainWindow
{
    readonly Handbook _book = new(Path.Combine(Settings.Dir, "so-tay.json"));

    void SetupHandbook()
    {
        _book.EditStaff = edit => Dispatcher.InvokeAsync(() => EditCatalogAsync(edit)).Task.Unwrap();
        _book.Changed += () => Dispatcher.BeginInvoke(ShowHandbook);
    }

    async Task EditCatalogAsync(Func<ModelCatalog, bool> edit)
    {
        if (_catalogError != null) throw new IOException("Bảng nhân sự đang bị lỗi: " + _catalogError);
        var draft = ModelCatalog.FromJson(_catalog.ToJson());
        foreach (var (k, models) in _catalog.Available) draft.Available[k] = models;
        if (!edit(draft)) return;
        await WriteStaff(draft, false);
        if (_catalogError != null) throw new IOException(_catalogError);
    }

    void HandbookVisible(object sender, DependencyPropertyChangedEventArgs e) => ShowHandbook();

    void ShowHandbook()
    {
        if (!HandbookHost.IsVisible) return;
        var offset = (HandbookHost.Content as Grid)?.Children.OfType<ScrollViewer>().FirstOrDefault()?.VerticalOffset ?? 0;
        var page = Ui.Page("Sổ tay công ty", "Công ty học sau mỗi dự án. Nhân viên có thể đổi sang AI khác, còn sổ tay thì ở lại.",
            Ui.Menu("Sổ tay", ("Mở dạng văn bản", OpenManual)), HandbookBody());
        HandbookHost.Content = page;
        page.Children.OfType<ScrollViewer>().First().ScrollToVerticalOffset(offset);
    }

    string TargetName(string target) => Handbook.Stages.TryGetValue(target, out var stage) ? stage : _catalog.Find(target)?.Title ?? target;

    StackPanel HandbookBody()
    {
        var (rules, changes, projects) = (_book.Rules, _book.Changes, _book.Projects);
        var improve = new CheckBox { IsChecked = _s.Improve, VerticalAlignment = VerticalAlignment.Center, Style = (Style)SettingsHost.Resources["ParticipationSwitch"] };
        improve.Click += (_, _) => { _s.Improve = improve.IsChecked == true; Guard(SaveSettings); };

        var learned = Ui.Stack(0);
        foreach (var group in rules.GroupBy(r => r.Target).OrderBy(g => Handbook.Stages.Keys.ToList().IndexOf(g.Key) is var i && i < 0 ? 99 : i))
        {
            learned.Children.Add(Ui.Text(TargetName(group.Key), 14, true, "AccentBrush"));
            ((FrameworkElement)learned.Children[^1]).Margin = new(0, learned.Children.Count > 1 ? 14 : 0, 0, 2);
            foreach (var r in group)
            {
                var from = r.Project == "" ? "Bạn viết" : $"{r.Project}, {Ui.Ago(r.At)}. {r.Why}";
                var row = Ui.Split(Ui.Stack(0, Ui.Text(r.Text), Ui.Muted((r.Model == null ? "" : $"Chỉ khi dùng {r.Model}. ") + from)),
                    Ui.IconButton("\uE74D", "Bỏ quy tắc", () => { if (Confirm("Bỏ quy tắc này?\n\n" + r.Text)) _book.RemoveRule(r.Id); }));
                row.Margin = new(0, 6, 0, 4);
                learned.Children.Add(row);
            }
        }
        if (rules.Count == 0) learned.Children.Add(Ui.Muted("Chưa có kinh nghiệm nào. Công ty sẽ ghi vào đây sau dự án đầu tiên, hoặc bạn tự thêm."));

        var log = Ui.Stack(0);
        foreach (var c in changes.Take(20))
        {
            UIElement right = c.Undone ? Ui.Badge("Đã hoàn tác") : Ui.Button("Hoàn tác", () => UndoChange(c), "LinkButton");
            var row = Ui.Split(Ui.Stack(0, Ui.Text(c.Title, 14.5, false, c.Undone ? "MutedBrush" : "TextBrush"), Ui.Muted($"{c.Project}, {Ui.Ago(c.At)}. {c.Why}")), right);
            row.Margin = new(0, log.Children.Count > 0 ? 12 : 0, 0, 0);
            log.Children.Add(row);
        }
        if (changes.Count == 0) log.Children.Add(Ui.Muted("Công ty chưa tự thay đổi gì."));

        var results = Ui.Stack(0);
        foreach (var p in projects.Take(10))
        {
            var facts = $"{Ui.Ago(p.At)} · {p.FixRounds} vòng sửa · bạn góp ý {p.Feedbacks} lần" + (p.Tests == 0 ? "" : $" · kiểm thử đạt {p.TestsOk}/{p.Tests}") +
                (p.FailedJobs == 0 ? "" : $" · {p.FailedJobs} việc hỏng") + (p.Usd is { } usd ? " · " + Price(usd) : "");
            var good = p.Outcome is Outcome.Approved;
            var row = Ui.Split(Ui.Stack(0, Ui.Text(p.Name, 14.5, true, wrap: false), Ui.Muted(facts)), Ui.Badge(Capital(Handbook.Result(p.Outcome)), good ? "ReadyBrush" : "WarningBrush"));
            row.Margin = new(0, results.Children.Count > 0 ? 12 : 0, 0, 0);
            results.Children.Add(row);
        }
        if (projects.Count == 0) results.Children.Add(Ui.Muted("Chưa có dự án nào hoàn thành từ khi có sổ tay."));

        var tracks = Ui.Stack(0);
        foreach (var g in _book.Tracks.GroupBy(t => t.Staff))
        {
            tracks.Children.Add(Ui.Text(TargetName(g.Key), 14, true));
            ((FrameworkElement)tracks.Children[^1]).Margin = new(0, tracks.Children.Count > 1 ? 10 : 0, 0, 0);
            foreach (var t in g) tracks.Children.Add(Ui.Muted(Handbook.Line(t)));
        }

        return Ui.Stack(12,
            Ui.Tiles(200, 12, [Ui.Stat("icon_rocket.png", projects.Count.ToString(), "dự án đã ghi kết quả"), Ui.Stat("icon_clipboard.png", rules.Count.ToString(), "kinh nghiệm đang dùng"),
                Ui.Stat("icon_trophy.png", _book.Active.ToString(), "thay đổi công ty tự làm")]),
            Setting("Tự hoàn thiện sau mỗi dự án", "Giám đốc họp rút kinh nghiệm rồi tự sửa quy trình và nhân sự. Các bước cần bạn duyệt, quyền sửa file và model của giám đốc luôn giữ nguyên.", improve),
            Ui.Card("Bản sắc công ty", Ui.Stack(4, Ui.Text(_book.Charter), Ui.Muted("Mọi nhân viên đều đọc trước khi làm. Chỉ bạn sửa được.")), Ui.Button("Sửa", EditCharter, "LinkButton")),
            Ui.Card("Kinh nghiệm đang áp dụng", learned, Ui.Button("Thêm", AddExperience, "SecondaryButton", "\uE710")),
            Ui.Card("Công ty đã tự thay đổi", log),
            Ui.Card("Kết quả các dự án", results),
            tracks.Children.Count == 0 ? null : new Expander { Header = "Thành tích theo vị trí và model", Content = tracks });
    }

    async void UndoChange(CompanyChange c)
    {
        try
        {
            if (!Confirm("Trả lại như trước thay đổi này?\n\n" + c.Title)) return;
            if (await _book.UndoAsync(c.Id) is { } problem) MessageBox.Show(this, "Chưa hoàn tác được: " + problem + ".", "Sổ tay công ty");
        }
        catch (Exception e) { Report(e); }
    }

    void EditCharter()
    {
        var text = Ui.Input("Bản sắc công ty", _book.Charter, multiline: true);
        text.Height = 200;
        text.MaxLength = 1500;
        Ui.Dialog(this, "Bản sắc công ty", Ui.Stack(8, Ui.Muted("Công ty là ai, làm việc thế nào. AI nào vào làm cũng theo điều này. Để trống là về mặc định."), text), "Lưu", () =>
        {
            _book.SetCharter(text.Text);
            return Task.FromResult<string?>(null);
        }, 620);
    }

    void AddExperience()
    {
        var targets = Handbook.Stages.Keys.Concat(_catalog.Staff.Select(s => s.Id)).ToList();
        var target = Ui.Choice(targets.Select(TargetName), 0);
        var text = Ui.Input("Ví dụ: Trang web luôn phải xem được trên điện thoại.", multiline: true);
        text.MaxLength = Handbook.MaxText;
        Ui.Dialog(this, "Thêm kinh nghiệm", Ui.Stack(12, Ui.Field("Áp dụng cho", target), Ui.Field("Nội dung", text, "Các AI không sửa hay bỏ được quy tắc bạn viết.")), "Thêm",
            () => Task.FromResult(_book.AddRule(targets[target.SelectedIndex], text.Text)));
    }

    void OpenManual()
    {
        var file = Path.Combine(Settings.Dir, "so-tay-cong-ty.md");
        Directory.CreateDirectory(Settings.Dir);
        File.WriteAllText(file, _book.ToManual(_catalog));
        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { file } });
    }

    /// <summary>Thay một AI bằng AI khác ở mọi vị trí. Vị trí, nhiệm vụ và kinh nghiệm giữ nguyên.</summary>
    void ReplaceAi()
    {
        var used = _catalog.Staff.GroupBy(s => (s.Agent, Model: (string?)s.Model)).Select(g => (g.Key.Agent, g.Key.Model, Text: $"{CliLocator.Name(g.Key.Agent)} · {g.Key.Model} ({g.Count()} vị trí)")).ToList();
        used.AddRange(_catalog.Staff.GroupBy(s => s.Agent).Where(g => g.Select(s => s.Model).Distinct().Count() > 1).Select(g => (g.Key, (string?)null, $"{CliLocator.Name(g.Key)} · mọi model ({g.Count()} vị trí)")));
        var free = _catalog.Models.Where(m => new[] { "low", "medium", "high" }.Any(x => _catalog.Usable(m.Agent, new(m.Id, x)).Model != null)).ToList();
        var from = Ui.Choice(used.Select(u => u.Text), 0);
        var to = Ui.Choice(free.Select(m => $"{CliLocator.Name(m.Agent)} · {m.Id}    ({m.Input} / {m.Output} USD)"), -1);
        Ui.Dialog(this, "Thay AI", Ui.Stack(12, _cts != null ? Ui.Text("Thay đổi áp dụng từ lượt sau.", 14, true, "WarningBrush") : null,
            Ui.Field("Đang dùng", from), Ui.Field("Thay bằng", to, "Người mới nhận bàn giao từ sổ tay công ty và làm tiếp theo quy trình cũ. Họa sĩ chỉ dùng được ChatGPT nên không chuyển sang hãng khác.")), "Thay", async () =>
        {
            if (to.SelectedIndex < 0) return "Hãy chọn model mới.";
            var (old, next) = (used[from.SelectedIndex], free[to.SelectedIndex]);
            var count = 0;
            await EditCatalogAsync(c => (count = c.Replace(old.Agent, old.Model, next.Agent, next.Id).Count) > 0);
            return count == 0 ? "Không có vị trí nào đổi được." : null;
        });
    }
}
