using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AiTeam.Core;
using AiTeam.Office;

namespace AiTeam;

/// <summary>Trang Tổng quan: bảng điều khiển của người chủ.</summary>
public partial class MainWindow
{
    /// <summary>Phiên dựng trang hiện hành, để kết quả đọc nền của trang cũ bị bỏ qua.</summary>
    object? _overview;

    sealed class OverviewData
    {
        public List<HistoryEntry>? Runs;
        public List<ProjectInfo> Projects = [];
        public string Git = "Đang đọc Git…";
    }

    FrameworkElement OverviewPage()
    {
        var token = _overview = new object();
        var data = new OverviewData();
        var summary = Ui.Muted("", 14);
        Border project = new(), needs = new(), stats = new(), recent = new();
        var body = Ui.Stack(12, Ui.Tiles(470, 12, [project, needs]), stats, recent);
        body.Margin = new(0, 0, 0, 4);
        var hour = DateTime.Now.Hour;
        var page = Ui.Page("Chào buổi " + (hour is >= 5 and < 11 ? "sáng" : hour is >= 11 and < 13 ? "trưa" : hour is >= 13 and < 18 ? "chiều" : "tối"), "", null, body);
        ((Panel)page.Children[0]).Children.Add(summary);

        string projectKey = "", needsKey = "", gitKey = "";

        // Chỉ dựng lại phần có nội dung đổi, để trang không nhấp nháy.
        void Refresh()
        {
            var running = _cts != null;
            var b = _board;
            var p = $"{Current}|{running}|{_approval != null}|{_office.IsEnabled}|{b?.Stage}|{b?.Percent}|{b?.PausedUntil}|{b?.Brief?.Name}|" +
                string.Join(";", b?.Jobs.Where(j => j.Active).Select(j => j.Id + j.Person + j.Activity) ?? []) +
                string.Join(";", _rows.Where(r => r.Info.State == StepState.Running).Select(r => r.Agent)) + $"|{data.Git}|{data.Projects.Count}";
            if (p != projectKey) { projectKey = p; project.Child = OverviewProject(data); }
            var n = $"{_approval != null}|{b?.Stage}|{running}|{_checking}|{_staged}|{data.Projects.Count}|" + string.Join(";", _waiting.Select(w => w.Workspace.WorktreeRoot)) +
                string.Join(";", _agents.Values.Select(a => $"{a.Exe != null}{a.LoggedIn}{a.Enabled.IsChecked}")) +
                string.Join(";", _leaves.Current.Select(l => $"{l.Agent}{l.Model}{l.Reason}{_leaves.When(l)}"));
            var count = OverviewNeeds(data, out var card, n != needsKey);
            if (card != null) { needsKey = n; needs.Child = card; }
            summary.Text = _approval != null ? "Công ty đang chờ bạn duyệt để làm tiếp."
                : running ? "Công ty đang làm việc" + (_office.IsEnabled && b != null ? $", đã xong {b.Percent}%." : ".")
                : Current == "" ? "Chọn hoặc tạo một dự án để bắt đầu."
                : count > 0 ? $"Có {count} việc đang chờ bạn." : "Mọi thứ đang yên, sẵn sàng nhận việc mới.";
        }

        async void ReadGit()
        {
            var path = gitKey = Current;
            if (path == "") return;
            string text;
            try { text = GitSummary(await Task.Run(() => new GitService(path).StatusAsync())); }
            catch (Exception) { text = "Chưa đọc được Git của dự án này"; }
            if (token != _overview || path != Current) return;
            data.Git = text;
            Refresh();
        }

        async void Read()
        {
            stats.Child = OverviewStats(null);
            recent.Child = Ui.Card(Ui.Muted("Đang đọc lịch sử và danh sách dự án…", 14));
            try
            {
                var (runs, projects) = await Task.Run(() => (_history.Read(), _projects.Load().OrderByDescending(x => x.LastOpened).ToList()));
                if (token != _overview) return;
                (data.Runs, data.Projects) = (runs, projects);
                stats.Child = OverviewStats(runs);
                recent.Child = Ui.Tiles(400, 12, [OverviewRuns(data), OverviewProjects(data)]);
                Refresh();
            }
            catch (Exception e)
            {
                if (token != _overview) return;
                stats.Child = null;
                recent.Child = Ui.Card(Ui.Empty("icon_no.png", "Không đọc được dữ liệu", e.Message, Ui.Button("Thử lại", RenderPage)));
            }
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            if (token != _overview || !page.IsVisible) { timer.Stop(); return; }
            if (gitKey != Current) ReadGit();
            Refresh();
        };
        page.IsVisibleChanged += (_, _) => { if (page.IsVisible) timer.Start(); else timer.Stop(); };

        Read();
        Refresh();
        ReadGit();
        return page;
    }

    void GoTo(int page) => ((RadioButton)Nav.Children[page]).IsChecked = true;

    static string ProjectName(OverviewData data, string path) =>
        data.Projects.FirstOrDefault(p => SamePath(p.Path, path))?.Name
        ?? (Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } leaf ? leaf : path);

    static string GitSummary(GitStatus s)
    {
        var changed = s.Staged.Concat(s.Unstaged).Concat(s.Untracked).Concat(s.Conflicts).DistinctBy(f => f.Path).Count();
        return string.Join("   ·   ", "Nhánh " + (s.Branch ?? "(không rõ)"), changed == 0 ? "không có file chưa commit" : $"{changed} file chưa commit",
            s.Upstream == null ? "chưa có nơi để đẩy lên" : s.Ahead == 0 ? "đã đẩy hết" : $"{s.Ahead} commit chưa đẩy");
    }

    // ---- Dự án đang mở ----

    Border OverviewProject(OverviewData data)
    {
        if (Current == "")
            return Ui.Card(Ui.Empty("icon_folder.png", "Chưa mở dự án", "Chọn một dự án có sẵn hoặc tạo dự án mới rồi giao việc cho công ty.",
                Ui.Primary("Chọn dự án", () => GoTo(1))));

        var b = _board;
        var running = _cts != null;
        // Chế độ một AI không dùng bảng công ty, bảng đang có là của lượt trước.
        var company = !running || _office.IsEnabled;
        if (!company) b = null;
        var (state, brush) = _approval != null ? ("Chờ bạn duyệt", "WarningBrush")
            : running ? b?.PausedUntil != null ? ("Công ty đang nghỉ", "WarningBrush") : ("Đang làm", "AccentBrush")
            : b == null ? ("Đang rảnh", "MutedBrush")
            : b.Stage == CompanyStage.Delivered ? ("Đã bàn giao", "ReadyBrush") : ("Đang dừng", "WarningBrush");

        var name = Ui.Heading(ProjectName(data, Current), 23);
        name.ToolTip = Current;
        var content = Ui.Stack(10, Ui.Split(Ui.Muted("Dự án đang mở"), Ui.Badge(state, brush)), name);
        name.Margin = new(0, 2, 0, 0);

        void Add(FrameworkElement child, double gap = 10)
        {
            child.Margin = new(0, gap, 0, 0);
            content.Children.Add(child);
        }

        if (b != null)
        {
            var steps = StageNames.Where(x => !b.Skipped.Contains(x.Stage)).ToList();
            var stage = Shown(b.Stage == CompanyStage.Stopped ? b.Reached : b.Stage);
            var at = steps.FindIndex(x => x.Stage == stage);
            var step = at < 0 ? "" : $"Bước {at + 1}/{steps.Count}: {steps[at].Name}";
            var title = b.Brief?.Name is { Length: > 0 } t ? t : FirstLine(b.Request);
            Add(Ui.Text(title, 14.5, true, wrap: false), 4);
            if (step != "") Add(Ui.Muted(step), 2);
            var percent = Ui.Text($"{b.Percent}%", 14, true);
            Add(Ui.Columns(12, (new(1, GridUnitType.Star), Ui.Bar(b.Percent / 100.0,
                b.Stage == CompanyStage.Delivered ? "ReadyBrush" : "AccentBrush")), (GridLength.Auto, percent)), 8);
        }

        if (running)
        {
            var working = b?.Jobs.Where(j => j.Active).ToList() ?? [];
            var people = working.GroupBy(j => j.Person).Select(g => g.First()).ToList();
            var solo = _rows.Where(r => r.Info.State == StepState.Running).ToList();
            var count = company ? people.Count : solo.Count;
            Add(Ui.Muted(_approval != null ? "Công ty dừng ở đây cho đến khi bạn trả lời." : count == 0 ? "Đang chuẩn bị việc tiếp theo…" : company ? $"{count} người đang làm" : $"{count} AI đang làm"), 12);
            if (people.Count > 0)
                Add(Ui.Tiles(200, 8, people.Take(4).Select(j =>
                {
                    var doing = j.Activity == "" ? j.Title : j.Activity;
                    return (UIElement)Ui.Columns(8, (GridLength.Auto, Ui.Portrait(_scene.ArtOf(j.Id) + "_1.png", 42)),
                        (new(1, GridUnitType.Star), Ui.Stack(0, Ui.Text(j.Person == "" ? j.Role : j.Person, 13.5, true, wrap: false), Ui.Muted(doing, 12.5, false))));
                })), 6);
            else if (!company)
                foreach (var r in solo) Add(Ui.Text(r.Agent, 13.5, false, wrap: false), 4);
            if (people.Count > 4) Add(Ui.Muted($"và {people.Count - 4} người nữa"), 6);
        }
        else
        {
            var note = b == null ? "Công ty đang rảnh. Giao việc, công ty sẽ phân tích, thiết kế rồi trình bạn duyệt."
                : b.Result != "" ? FirstLine(b.Result) : "Lượt làm việc này chưa xong. Mở trang Làm việc để xem và giao việc tiếp.";
            Add(Ui.Muted(note, 13.5), 10);
        }

        var main = Ui.Primary(_approval != null ? "Duyệt ngay" : running ? "Xem tiến độ" : "Giao việc mới", () =>
        {
            WorkNav.IsChecked = true;
            if (_cts == null) PromptBox.Focus();
        });
        main.HorizontalAlignment = HorizontalAlignment.Left;
        Add(main, 14);

        var branch = Ui.Text(data.Git, 13, wrap: false);
        var git = Ui.ClickCard(Ui.Columns(8, (GridLength.Auto, Ui.Picture("icon_branch.png", 22)), (new(1, GridUnitType.Star), branch),
            (GridLength.Auto, Ui.Glyph("\uE76C", 12, "MutedBrush"))), "Mở trang Git: " + data.Git, () => GitNav.IsChecked = true, padding: 8);
        Add(git, 12);
        return Ui.Card(content);
    }

    // ---- Cần bạn xử lý ----

    /// <summary>Trả về số việc đang chờ; chỉ dựng thẻ khi build là true.</summary>
    int OverviewNeeds(OverviewData data, out Border? card, bool build)
    {
        var items = new List<(string Icon, string Title, string Detail, string Action, Action Click)>();
        if (_approval != null)
        {
            var title = _board?.Stage switch
            {
                CompanyStage.ClientReview => "Sản phẩm chờ bạn nghiệm thu", CompanyStage.DesignApproval => "Giao diện chờ bạn duyệt", _ => "Hồ sơ thiết kế dự án chờ bạn duyệt"
            };
            items.Add(("icon_clipboard.png", title,
                Current == "" ? "" : ProjectName(data, Current), "Mở", () => WorkNav.IsChecked = true));
        }
        foreach (var item in _waiting)
        {
            // Bản sao nhóm đang làm thì chưa tới lượt người dùng.
            if (_cts != null && item.Workspace.WorktreeRoot == _pending?.WorktreeRoot) continue;
            items.Add(("icon_handover.png", "Thay đổi chờ gộp: " + ProjectName(data, item.Workspace.ProjectDir), FirstLine(item.Request), "Xem thay đổi", () =>
            {
                if (Current != item.Workspace.ProjectDir && !SamePath(Current == "" ? "." : Current, item.Workspace.ProjectDir)) SelectProject(item.Workspace.ProjectDir);
                if (_pending?.WorktreeRoot != item.Workspace.WorktreeRoot && Idle) OpenPendingAsync(item);
                WorkNav.IsChecked = true;
                Tabs.SelectedItem = DiffTab;
            }));
        }
        if (!_checking)
        {
            var leaves = _leaves.Current;
            foreach (var a in _agents.Values.Where(a => a.Enabled.IsChecked == true))
            {
                var name = CliLocator.Name(a.Kind);
                void Settings() => SettingsNav.IsChecked = true;
                if (a.Exe == null) items.Add(("icon_gear.png", name + " chưa được cài", "Cài công cụ dòng lệnh để AI này tham gia làm việc.", "Cài đặt", Settings));
                else if (!a.LoggedIn) items.Add(("icon_gear.png", name + " chưa đăng nhập", "Đăng nhập xong, AI này mới nhận được việc.", "Cài đặt", Settings));
                else foreach (var l in leaves.Where(l => l.Agent == a.Kind))
                    items.Add(("icon_sick.png", LeaveBook.Who(l) + " đang nghỉ",
                        $"{Capital(LeaveBook.Why(l.Reason))}; {_leaves.When(l)}.", "Cài đặt", Settings));
            }
        }

        if (_staged && _cts == null) items.Add(("icon_rocket.png", $"Bản {_update!.Version} đã sẵn sàng", "Khởi động lại app để dùng bản mới. Dữ liệu của bạn giữ nguyên.", "Cập nhật", RestartToUpdate));

        card = null;
        if (!build) return items.Count;
        var list = Ui.Stack(8);
        foreach (var (icon, title, detail, action, click) in items)
        {
            if (list.Children.Count > 0) { var line = Ui.Line(); line.Margin = new(0, 8, 0, 0); list.Children.Add(line); }
            var row = Ui.Columns(12, (GridLength.Auto, Ui.Picture(icon, 36)),
                (new(1, GridUnitType.Star), Ui.Stack(0, Ui.Text(title, 14.5, true), detail == "" ? null : Ui.Muted(detail, 13, icon != "icon_handover.png"))),
                (GridLength.Auto, Ui.Button(action, click)));
            if (list.Children.Count > 0) row.Margin = new(0, 8, 0, 0);
            list.Children.Add(row);
        }
        if (_checking) list.Children.Add(Ui.Muted("Đang kiểm tra các AI…", 13.5));
        else if (items.Count == 0)
        {
            var calm = Ui.Row(12, Ui.Picture("icon_ok.png", 28), Ui.Text("Không có gì cần bạn xử lý", 14.5, brush: "MutedBrush"));
            list.Children.Add(calm);
        }
        card = Ui.Card("Cần bạn xử lý", list, items.Count > 0 ? Ui.Badge(items.Count.ToString(), "WarningBrush") : null);
        return items.Count;
    }

    static string Capital(string text) => text == "" ? "" : char.ToUpper(text[0]) + text[1..];

    // ---- Số liệu 30 ngày ----

    static FrameworkElement OverviewStats(List<HistoryEntry>? all)
    {
        var from = DateTimeOffset.Now.AddDays(-30);
        var runs = all?.Select(x => x.Run).OfType<RunHistory>().Where(r => r.Started >= from).ToList();
        var passed = runs?.Count(r => r.Result is "Đạt" or "Xong") ?? 0;
        var time = TimeSpan.FromTicks(runs?.Sum(r => r.Duration.Ticks) ?? 0);
        var usd = runs?.Sum(r => r.EstimatedUsd ?? 0) ?? 0;

        Border Stat(string icon, string value, string label, string tip)
        {
            var s = Ui.Stat(icon, runs == null ? "…" : value, label);
            s.ToolTip = tip;
            return s;
        }

        var title = Ui.Muted("Trong 30 ngày qua");
        // Hai cặp ô: rộng thì bốn ô một hàng, hẹp thì hai hàng hai ô.
        static UIElement Pair(UIElement a, UIElement b) => Ui.Columns(12, (new(1, GridUnitType.Star), a), (new(1, GridUnitType.Star), b));
        return Ui.Stack(8, title, Ui.Tiles(400, 12,
        [
            Pair(Stat("icon_rocket.png", $"{runs?.Count}", "Lượt chạy", "Số lần bạn giao việc"),
            Stat("icon_trophy.png", runs is { Count: > 0 } ? $"{100.0 * passed / runs.Count:0}%" : "–", "Tỉ lệ đạt", $"{passed} lượt đạt hoặc làm xong trên {runs?.Count ?? 0} lượt")),
            Pair(Stat("icon_hourglass.png", time.TotalHours >= 1 ? time.TotalHours.ToString("0.#", CultureInfo.GetCultureInfo("vi-VN")) + " giờ" : $"{(int)Math.Ceiling(time.TotalMinutes)} phút",
                "Thời gian làm", "Tổng thời gian các lượt chạy"),
            Stat("icon_coin.png", Price(usd), "Chi phí ước tính", "Quy đổi theo giá API để so sánh; gói thuê bao trừ vào hạn mức."))
        ]));
    }

    // ---- Gần đây ----

    Border OverviewRuns(OverviewData data)
    {
        var list = Ui.Stack(8);
        foreach (var r in data.Runs!.Select(x => x.Run).OfType<RunHistory>().Take(5))
        {
            if (list.Children.Count > 0) { var line = Ui.Line(); line.Margin = new(0, 8, 0, 0); list.Children.Add(line); }
            var result = ResultLabel(r);
            result.Margin = new(0);
            var request = Ui.Text(FirstLine(r.Request), 14, wrap: false);
            request.ToolTip = r.Request;
            var row = Ui.Stack(2, request, Ui.Columns(12, (GridLength.Auto, result),
                (new(1, GridUnitType.Star), Ui.Muted(ProjectName(data, r.Project), 12.5, false)), (GridLength.Auto, Ui.Muted(Ui.Ago(r.Started), 12.5))));
            if (list.Children.Count > 0) row.Margin = new(0, 8, 0, 0);
            list.Children.Add(row);
        }
        if (list.Children.Count == 0)
            list.Children.Add(Ui.Empty("icon_history.png", "Chưa có lượt chạy", "Giao việc đầu tiên, kết quả sẽ hiện ở đây.", Ui.Button("Tới trang Làm việc", () => WorkNav.IsChecked = true)));
        return Ui.Card("Lượt chạy gần đây", list, Ui.Button("Xem tất cả", () => GoTo(5), "LinkButton"));
    }

    Border OverviewProjects(OverviewData data)
    {
        var list = Ui.Stack(8);
        foreach (var p in data.Projects.Take(5))
        {
            var open = Current != "" && SamePath(Current, p.Path);
            var path = Ui.Muted(ShortenPath(p.Path, 44), 12.5, false);
            path.ToolTip = p.Path;
            var words = Ui.Stack(0, Ui.Text(p.Name, 14, true, wrap: false), path);
            var right = open ? (UIElement)Ui.Badge("Đang mở", "ReadyBrush") : Ui.Muted(Ui.Ago(p.LastOpened), 12.5);
            list.Children.Add(Ui.Stack(0, Ui.ClickCard(Ui.Split(words, right), "Mở dự án " + p.Name, () => SelectProject(p.Path), open, 8)));
            if (list.Children.Count > 1) ((FrameworkElement)list.Children[^1]).Margin = new(0, 8, 0, 0);
        }
        if (list.Children.Count == 0)
            list.Children.Add(Ui.Empty("icon_folder.png", "Chưa có dự án", "Thêm một thư mục hoặc tạo dự án mới.", Ui.Button("Tới trang Dự án", () => GoTo(1))));
        return Ui.Card("Dự án gần đây", list, Ui.Button("Xem tất cả", () => GoTo(1), "LinkButton"));
    }
}
