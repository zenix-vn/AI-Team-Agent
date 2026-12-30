using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AiTeam.Core;
using AiTeam.Office;
using AiTeam.Views;

namespace AiTeam;

/// <summary>Trang công ty: văn phòng hoạt hình, thanh nhiệm vụ, hộp thoại của giám đốc và ngăn hồ sơ.</summary>
public partial class MainWindow
{
    readonly BoardStore _boards = new(Path.Combine(Settings.Dir, "cong-ty"));
    readonly DispatcherTimer _office = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly OfficeScene _scene = new();
    readonly LeaveBook _leaves = new(Path.Combine(Settings.Dir, "nghi-phep.json"));
    readonly LeaveBoard _leaveDrawer = new(), _leavePage = new();
    readonly DispatcherTimer _leaveClock = new() { Interval = TimeSpan.FromSeconds(20) };
    Dictionary<string, string> _away = [];
    bool _closed;
    // Nhân viên cập nhật từ luồng nền; giao diện chỉ đọc bản mới nhất theo nhịp của _office.
    readonly Dictionary<string, StringBuilder> _work = [];
    volatile CompanyBoard? _board;
    CompanyBoard? _shown;
    string? _personJob;
    string _briefKey = "", _jobKey = "";
    int _logLength = -1;
    TaskCompletionSource<string?>? _approval;

    sealed record JobChoice(string Id, string Label);

    static string Clock(TimeSpan t) => t < TimeSpan.Zero ? "0:00" : t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    static string StateName(JobState s) => s switch
    {
        JobState.Working => "▶ Đang làm", JobState.Merging => "⇄ Đang ghép", JobState.Done => "✓ Xong", JobState.Failed => "✕ Không làm được",
        JobState.Blocked => "✕ Bị kẹt", JobState.Canceled => "■ Đã dừng", _ => "○ Đang chờ"
    };

    void SetupCompany()
    {
        Office.Floor.Child = _scene;
        Office.LeaveHost.Content = _leaveDrawer;
        LeavePage.Content = _leavePage;
        Office.LeaveChip.Click += (_, _) => ShowDrawer(Office.LeaveTab);
        _leaves.Changed += () => Dispatcher.BeginInvoke(RenderLeaves);
        _leaveClock.Tick += (_, _) => RenderLeaves();
        _leaveClock.Start();
        _scene.Picked += id => { _personJob = id; ShowDrawer(Office.PersonTab); RenderCompany(); };
        Office.FileButton.Click += (_, _) => { if (Office.Drawer.IsVisible) HideDrawer(); else ShowDrawer(Office.ProjectTab); };
        Office.PersonJobs.SelectionChanged += (_, _) =>
        {
            if (Office.PersonJobs.SelectedItem is JobChoice c && c.Id != _personJob) { _personJob = c.Id; RenderCompany(); }
        };
        Office.Track.SizeChanged += (_, _) => FillBar(false);
        Office.SizeChanged += (_, _) => Compact();
        // Thấp quá thì hình văn phòng chỉ còn một mẩu, ẩn đi cho gọn.
        Office.Floor.SizeChanged += (_, e) => Office.Floor.Opacity = e.NewSize.Height < 110 ? 0 : 1;
        _office.Tick += (_, _) => RenderCompany();
        Office.ApproveButton.Click += (_, _) => _approval?.TrySetResult(null);
        Office.ReviseButton.Click += (_, _) =>
        {
            var text = Office.Feedback.Text.Trim();
            if (text == "") { StatusText.Text = "Hãy ghi góp ý trước khi gửi."; Office.Feedback.Focus(); return; }
            _approval?.TrySetResult(text);
        };
        Office.OpenProductButton.Click += (_, _) => Guard(() => OpenProduct(_board?.Stage == CompanyStage.DesignApproval));
        ShowBoard(null);
        RenderLeaves();
    }

    /// <summary>Đang trình khách mà cửa sổ thấp: hồ sơ cần đọc chiếm hết chỗ, văn phòng và thanh các bước tạm cất.</summary>
    bool Reviewing => _approval != null && Office.Drawer.Visibility == Visibility.Visible && ActualHeight < 860;

    void ShowProjectBar() => ProjectBar.Visibility = Nav.Children.OfType<RadioButton>().ToList().FindIndex(x => x.IsChecked == true) is >= 0 and var i
        && (Pages.Children[i] is GitView or DesignView || Pages.Children[i] is WorkView && !Reviewing) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Cửa sổ hẹp: nút chỉ còn icon, thanh tiến độ ngắn lại, mở hồ sơ thì tạm cất lời chào của giám đốc.</summary>
    void Compact()
    {
        var narrow = Office.ActualWidth < 1000;
        Office.Road.Width = narrow ? 70 : 150;
        Office.FileLabel.Visibility = Office.LeaveText.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(Office.FileButton, Office.FileLabel.Text);
        System.Windows.Automation.AutomationProperties.SetName(Office.LeaveChip, Office.LeaveText.Text);
        Office.LeaveChip.ToolTip = Office.LeaveText.Text + "\nXem lịch nghỉ và ai làm thay";
        ParallelLabel.Text = narrow ? "Cùng lúc" : "Người làm cùng lúc"; ApproveBox.Content = narrow ? "Tôi duyệt" : "Trình tôi duyệt";
        // Đang chạy thì có thêm nút Dừng, mà ô này cũng không đổi được nữa.
        ApproveBox.Visibility = narrow && _office.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        var open = Office.Drawer.Visibility == Visibility.Visible;
        if (open && Office.ActualWidth > 0) Office.DrawerColumn.Width = new(Math.Clamp(Office.ActualWidth * (narrow ? 0.55 : _approval != null ? 0.5 : 0.36), 300, _approval != null ? 860 : 620));
        var review = Reviewing;
        Office.Stages.Visibility = Office.Floor.Visibility = review ? Visibility.Collapsed : Visibility.Visible;
        Office.FloorColumn.MinWidth = review ? 0 : 160;
        Office.FloorColumn.Width = review ? new(0) : new(1, GridUnitType.Star);
        if (open) Office.SplitColumn.Width = new(review ? 0 : 12);
        if (review) Office.DrawerColumn.Width = new(1, GridUnitType.Star);
        ShowProjectBar();
        // Lời chào không cần trả lời thì nhường chỗ.
        if (narrow && open && _approval == null && !_closed) Office.Dialog.Visibility = Visibility.Collapsed;
    }

    /// <summary>Cập nhật lịch nghỉ ở mọi nơi: bàn trống, thanh trên cùng, ngăn hồ sơ và trang Nhân sự.</summary>
    void RenderLeaves()
    {
        var away = new Dictionary<string, string>();
        foreach (var s in _catalog.Staff)
            if (OffOf(s) is { } l) away[s.Id] = $"{LeaveBook.Why(l.Reason).Split(',')[0]}, {_leaves.When(l)}";
        var changed = away.Count != _away.Count || away.Any(x => _away.GetValueOrDefault(x.Key) != x.Value);
        _away = away;
        var off = _leaves.Current;
        Office.LeaveChip.Visibility = off.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Office.LeaveText.Text = off.Count == 1 ? $"{CliLocator.Name(off[0].Agent).Split(' ')[0]} {_leaves.When(off[0])}" : $"{off.Select(l => l.Agent).Distinct().Count()} AI đang nghỉ";
        Compact();
        _leaveDrawer.Show(_leaves, _catalog, _s.Models, false);
        _leavePage.Show(_leaves, _catalog, _s.Models, true);
        if (!changed) return;
        ShowStaff();
        if (!_checking) foreach (var v in _agents.Values) ShowAgent(v);
        _shown = null;
        RenderCompany();
    }

    Leave? OffOf(Staff s) => _leaves.Of(s.Agent, _s.Models.GetValueOrDefault(s.Agent) is { Length: > 0 } forced ? forced : _catalog.Usable(s.Agent, s.Pick).Model);

    /// <summary>Mở hồ sơ công ty của một dự án, hoặc công ty đang rảnh nếu chưa có gì.</summary>
    void ShowBoard(CompanyBoard? board)
    {
        _board = board;
        _shown = null;
        _personJob = null;
        _briefKey = _jobKey = _designKey = _docKey = "";
        _furthest = 0;
        lock (_work) _work.Clear();
        HideDrawer();
        Greet();
        RenderCompany();
        RenderPerson();
    }

    void StartCompany() { _office.Start(); ShowBoard(null); }

    void StopCompany(string project)
    {
        _office.Stop();
        Greet();
        Compact();
        RenderCompany();
        if (_board is { } b) Guard(() => _boards.Save(project, b));
    }

    void ShowDrawer(TabItem tab)
    {
        tab.IsSelected = true;
        if (Office.Drawer.Visibility == Visibility.Visible) return;
        Office.Drawer.Visibility = Visibility.Visible;
        Office.SplitColumn.Width = new(12);
        Office.FileLabel.Text = "Đóng hồ sơ";
        Compact();
        if (_personJob == null && tab == Office.PersonTab) RenderPerson();
    }

    void HideDrawer()
    {
        Office.Drawer.Visibility = Visibility.Collapsed;
        Office.SplitColumn.Width = Office.DrawerColumn.Width = new(0);
        Office.FileLabel.Text = "Hồ sơ dự án";
        _personJob = null;
        if (_approval == null && !_office.IsEnabled) Office.Dialog.Visibility = Visibility.Visible;
        Compact();
    }

    /// <summary>Lời giám đốc khi không cần khách quyết định gì.</summary>
    void Greet()
    {
        Office.Answer.Visibility = Visibility.Collapsed;
        var b = _board;
        Office.Dialog.Visibility = _office.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        _closed = false;
        Office.Face.Background = Art.Face(b?.Stage == CompanyStage.Stopped ? "director_6.png" : b == null ? "director_1.png" : "director_4.png");
        (Office.ApprovalTitle.Text, Office.ApprovalHint.Text) = b?.Stage switch
        {
            null => ("Chào sếp! Hôm nay mình làm dự án gì?", "Ghi điều sếp muốn ở ô bên dưới. Công ty phân tích, thiết kế dự án rồi trình sếp duyệt; làm xong giao diện lại trình sếp xem rồi mới lập trình."),
            CompanyStage.Delivered => ("Đã bàn giao!", b.Result),
            _ => ("Dự án đang dừng", b.Result)
        };
    }

    void AddWork(string job, AgentEvent ev)
    {
        lock (_work)
        {
            if (!_work.TryGetValue(job, out var log)) _work[job] = log = new();
            log.Append(ev.Kind switch
            {
                EventKind.Tool => $"\n› {LiveText.Tool(ev.Text)}\n", EventKind.Info => $"\n[{ev.Text}]\n",
                EventKind.Error => $"\nLỗi: {ev.Text}\n", _ => LiveText.Message(ev.Text)
            });
            if (log.Length > 80_000) log.Remove(0, log.Length - 60_000);
        }
    }

    async Task<string?> AskClientAsync(CompanyBoard board, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = ct.Register(() => answer.TrySetCanceled(ct));
        var gate = Guid.NewGuid().ToString("N")[..12];
        await Dispatcher.InvokeAsync(() =>
        {
            (_approval, _gate) = (answer, gate);
            var again = board.Docs?.Any(d => d.Version > 1) == true;
            (string Title, string Hint, string Yes, string See, string Status) = board.Stage switch
            {
                CompanyStage.DesignApproval => ("Giao diện xong rồi, mời sếp xem!", "Bấm vào từng ảnh để xem lớn. Muốn đổi gì thì ghi góp ý, công ty sẽ sửa rồi trình lại. Sếp duyệt xong mới lập trình.",
                    "Duyệt giao diện", "Mở thư mục thiết kế", "Công ty đang chờ bạn duyệt giao diện."),
                CompanyStage.ClientReview => ("Sản phẩm xong rồi, mời sếp nghiệm thu!", "Mở sản phẩm để dùng thử. Muốn sửa gì thì ghi góp ý, công ty sẽ sửa, kiểm thử lại rồi trình lại.",
                    "Nghiệm thu", "Mở sản phẩm", "Công ty đang chờ bạn nghiệm thu sản phẩm."),
                _ => (again ? "Đã bổ sung theo góp ý, mời sếp duyệt lại!" : "Mời sếp duyệt hồ sơ và thiết kế dự án!",
                    "Xem bản phân tích và thiết kế trong hồ sơ dự án. Chưa đúng ý thì ghi góp ý, công ty sẽ phân tích, bổ sung tài liệu rồi trình lại.",
                    "Đồng ý, bắt đầu làm", "", "Công ty đang chờ bạn duyệt hồ sơ và thiết kế dự án.")
            };
            (Office.ApprovalTitle.Text, Office.ApprovalHint.Text) = (Title, Hint);
            (Office.ApproveButton.Content, Office.OpenProductButton.Content) = (Yes, See);
            Office.OpenProductButton.Visibility = See != "" ? Visibility.Visible : Visibility.Collapsed;
            Office.Feedback.Clear();
            Office.Face.Background = Art.Face("director_4.png");
            Office.Dialog.Visibility = Office.Answer.Visibility = Visibility.Visible;
            Tabs.SelectedIndex = 0;
            StatusText.Text = Status;
            RenderCompany();
            ShowDrawer(board.Stage == CompanyStage.DesignApproval && Screens(WorkFolder).Count > 0 ? Office.DesignTab : Office.ProjectTab);
            Compact();
            Office.BriefBox.ScrollToHome();
            Attention();
            _bot?.Present(board, gate, board.Stage == CompanyStage.DesignApproval ? Screens(WorkFolder).Take(10).Select(s => (s.File, s.Name)).ToList() : []);
        });
        try
        {
            var reply = await answer.Task;
            if (_answered != gate) _bot?.Say(string.IsNullOrWhiteSpace(reply) ? "Bạn đã duyệt trên máy tính, công ty làm tiếp." : "Bạn đã gửi góp ý trên máy tính, công ty đang xử lý.", silent: true);
            return reply;
        }
        finally
        {
            await Dispatcher.InvokeAsync(() =>
            {
                (_approval, _gate) = (null, null);
                HideDrawer();
                Greet();
                StatusText.Text = "Công ty đang làm việc…";
            });
        }
    }

    /// <summary>Các bước hiện cho khách. Bước nội bộ đứng ngay sau một bước thì gộp chung với bước đó.</summary>
    static readonly (CompanyStage Stage, string Name, string Wait)[] StageNames =
    [
        (CompanyStage.Reception, "Tiếp nhận", ""), (CompanyStage.Intake, "Phân tích yêu cầu", ""), (CompanyStage.Planning, "Thiết kế dự án", ""), (CompanyStage.Approval, "Bạn duyệt hồ sơ", "Chờ bạn duyệt"),
        (CompanyStage.Briefing, "Các phòng phân tích", ""), (CompanyStage.Design, "Thiết kế giao diện", ""), (CompanyStage.DesignApproval, "Bạn duyệt giao diện", "Chờ bạn duyệt"),
        (CompanyStage.Slicing, "Cắt giao diện", ""), (CompanyStage.Production, "Lập trình", ""), (CompanyStage.Testing, "Kiểm thử", ""),
        (CompanyStage.ClientReview, "Bạn nghiệm thu", "Chờ bạn nghiệm thu"), (CompanyStage.Delivered, "Bàn giao", "")
    ];
    static CompanyStage Shown(CompanyStage stage) => stage switch { CompanyStage.DesignReview => CompanyStage.Design, CompanyStage.Acceptance => CompanyStage.Testing, _ => stage };

    // Khách góp ý thì công ty quay lại bước tiếp nhận; những bước đã qua vẫn giữ dấu đã xong.
    CompanyStage _furthest;

    void RenderCompany()
    {
        var b = _board;
        if (b != null && ReferenceEquals(b, _shown) && !_office.IsEnabled) return;
        var name = b?.Brief?.Name is { Length: > 0 } n ? n : b == null ? "Công ty đang rảnh, chờ yêu cầu của bạn" : "Dự án mới";
        Office.ProjectName.Text = name;
        Office.ProjectName.ToolTip = b?.Request;
        Office.Progress.Value = b?.Percent ?? 0;
        FillBar(true);
        var active = b?.Jobs.Where(j => j.Active).Select(j => j.Person).Distinct().Count() ?? 0;
        var usd = b?.Jobs.Sum(j => j.Usd ?? 0) ?? 0;
        Office.PercentText.Text = $"{b?.Percent ?? 0}%";
        Office.People.Text = active.ToString();
        Office.Time.Text = b == null ? "" : Clock((b.Ended ?? DateTimeOffset.Now) - b.Started);
        Office.Cost.Text = Price(usd);
        Office.PeopleChip.Visibility = active > 0 ? Visibility.Visible : Visibility.Collapsed;
        Office.TimeChip.Visibility = b != null ? Visibility.Visible : Visibility.Collapsed;
        Office.CostChip.Visibility = usd > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (b?.Stage != _shown?.Stage || b?.Skipped.Count != _shown?.Skipped.Count || _shown == null) RenderStages(b);
        _shown = b;
        if (_office.IsEnabled && _approval == null && (b?.PausedUntil != null) != _closed)
        {
            _closed = b?.PausedUntil != null;
            Office.Dialog.Visibility = _closed ? Visibility.Visible : Visibility.Collapsed;
            if (b?.PausedUntil is { } open)
            {
                Office.Face.Background = Art.Face("director_5.png");
                Office.ApprovalTitle.Text = $"Cả công ty đang nghỉ, mở cửa lại khoảng {_leaves.Clock(open)}";
                Office.ApprovalHint.Text = "Mọi AI đều hết hạn mức hoặc mất liên lạc. Phần đã làm được giữ nguyên, sếp cứ để app chạy, đến giờ công ty tự làm tiếp. Cần gấp thì xem Lịch nghỉ để gọi đi làm lại, hoặc bấm Dừng.";
                Attention();
            }
        }

        _scene.Show(b, _catalog.Staff, _personJob, _away);
        RenderBrief(b);
        RenderDesigns(b);
        RenderDocs(b);
        if (Office.PersonTab.IsSelected) RenderPerson();
    }

    void FillBar(bool smooth)
    {
        var width = Math.Max(0, Office.Track.ActualWidth * Office.Progress.Value / 100);
        if (Office.Bar.Tag is double old && Math.Abs(old - width) < 0.5) return;
        Office.Bar.Tag = width;
        Office.Bar.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(smooth && !Effects.Calm ? 700 : 0)) { EasingFunction = new CubicEase() });
    }

    void RenderStages(CompanyBoard? b)
    {
        Office.Stages.Items.Clear();
        var stage = b?.Stage == CompanyStage.Stopped ? b.Reached : b?.Stage;
        if (stage is { } real) stage = Shown(real);
        if (stage > _furthest) _furthest = stage.Value;
        var stopped = b?.Stage == CompanyStage.Stopped;
        var steps = StageNames.Where(x => b?.Skipped.Contains(x.Stage) != true).ToList();
        for (var i = 0; i < steps.Count; i++)
        {
            var (s, name, wait) = steps[i];
            var passed = stage != null && stage != s && _furthest > s || stage == CompanyStage.Delivered;
            var here = stage == s && !passed;
            var fill = passed ? "ReadyBrush" : here ? stopped ? "WarningBrush" : "AccentBrush" : "RaisedBrush";
            var mark = new TextBlock
            {
                Text = passed ? "✓" : here && stopped ? "■" : $"{i + 1}", FontWeight = FontWeights.Bold, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            mark.SetResourceReference(TextBlock.ForegroundProperty, passed || here ? "OnAccentBrush" : "MutedBrush");
            var dot = new Border { Width = 28, Height = 28, CornerRadius = new(14), BorderThickness = new(2.5), Child = mark, HorizontalAlignment = HorizontalAlignment.Center };
            dot.SetResourceReference(Border.BackgroundProperty, fill);
            dot.SetResourceReference(Border.BorderBrushProperty, passed || here ? "InkBrush" : "BorderBrush");
            if (here && !stopped && !Effects.Calm)
            {
                var beat = new ScaleTransform(1, 1);
                (dot.RenderTransform, dot.RenderTransformOrigin) = (beat, new(0.5, 0.5));
                var a = new DoubleAnimation(1, 1.16, TimeSpan.FromMilliseconds(620)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
                beat.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                beat.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            // Đường nối tới bước trước và bước sau.
            var road = new Grid { Height = 28 };
            road.ColumnDefinitions.Add(new());
            road.ColumnDefinitions.Add(new());
            foreach (var side in new[] { 0, 1 }.Where(x => x == 0 ? i > 0 : i < steps.Count - 1))
            {
                var line = new Border { Height = 5, VerticalAlignment = VerticalAlignment.Center };
                line.SetResourceReference(Border.BackgroundProperty, passed || here && side == 0 ? "ReadyBrush" : "RaisedBrush");
                Grid.SetColumn(line, side);
                road.Children.Add(line);
            }
            Grid.SetColumnSpan(dot, 2);
            road.Children.Add(dot);
            var label = new TextBlock
            {
                Text = here && !stopped && wait != "" ? wait : name,
                FontSize = 11.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(4, 2, 4, 0), FontWeight = here ? FontWeights.Bold : FontWeights.Normal
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, passed || here ? "TextBrush" : "MutedBrush");
            Office.Stages.Items.Add(new StackPanel { Children = { road, label } });
        }
    }

    static void Write(RichTextBox box, string markdown)
    {
        var section = new Section { TextAlignment = TextAlignment.Left };
        AddMarkdown(section, markdown);
        box.Document = new FlowDocument(section) { PagePadding = new(6), FontFamily = box.FontFamily, FontSize = box.FontSize };
    }

    void RenderBrief(CompanyBoard? b)
    {
        var text = new StringBuilder();
        if (b == null)
            text.Append("Bạn là chủ đầu tư. Ghi điều bạn muốn có ở ô bên dưới, công ty sẽ:\n\n- tiếp nhận, phân tích yêu cầu và thiết kế dự án, rồi **trình bạn duyệt**\n- các phòng chuyên môn phân tích phần của mình, rồi thiết kế giao diện và **trình bạn xem**\n" +
                "- cắt giao diện, lập trình, nhiều người làm song song\n- kiểm thử theo từng yêu cầu, sửa lỗi rồi kiểm thử lại\n- **trình bạn nghiệm thu** và bàn giao\n\nBạn góp ý ở bước nào thì công ty phân tích, bổ sung tài liệu, sửa rồi trình lại.\n\nMọi nhân viên đều là model AI của Claude, ChatGPT hoặc Gemini.");
        else
        {
            if (b.Result != "") text.Append($"## {(b.Stage switch { CompanyStage.Delivered => "Bàn giao", CompanyStage.ClientReview or CompanyStage.DesignApproval => "Báo cáo của công ty", _ => "Chưa bàn giao" })}\n{b.Result}\n\n");
            // Khách vừa góp ý hồ sơ: cho thấy ngay góp ý đã vào tài liệu nào.
            if (b.Stage == CompanyStage.Approval && b.Docs is { } docs && docs.GroupBy(d => d.Title).Select(g => g.Last()).Where(d => d.Change != "").ToList() is { Count: > 0 } changed)
                text.Append("## Đã bổ sung theo góp ý của bạn\n" + string.Join("\n", changed.Select(d => $"**{d.Title}, bản {d.Version}**\n{d.Change}")) + "\n\n");
            if (b.Brief is { } brief)
            {
                text.Append($"## Mô tả\n{brief.Description}\n");
                if (brief.Goals.Count > 0) text.Append("\n## Mục tiêu\n" + string.Join("\n", brief.Goals.Select(g => "- " + g)) + "\n");
                if (brief.Requirements.Count > 0)
                    text.Append("\n## Yêu cầu\n" + string.Join("\n", brief.Requirements.Select(r =>
                        $"{(r.Met switch { true => "✓", false => "✕", _ => "○" })} **{r.Id}. {r.Title}**" + (r.Accept == "" ? "" : $"\nĐạt khi: {r.Accept}") + (r.Note == "" ? "" : $"\nGhi chú: {r.Note}"))) + "\n");
                if (brief.Assumptions.Count > 0) text.Append("\n## Công ty tự quyết vì bạn chưa nói rõ\n" + string.Join("\n", brief.Assumptions.Select(a => "- " + a)) + "\n");
            }
            else if (b.Stage != CompanyStage.Stopped) text.Append("Phòng Phân tích đang đọc yêu cầu và viết mô tả dự án…\n");
            if (b.Plan != "") text.Append($"\n## Thiết kế dự án\n{System.Text.RegularExpressions.Regex.Replace(b.Plan, "(?m)^#+ ", "#### ")}\n");
            var parts = b.Jobs.Where(j => j.Planned && j.Id[0] == 'T').ToList();
            if (parts.Count > 0) text.Append("\n## Phân công\n" + string.Join("\n", parts.Select(j => $"- {j.Id}. {j.Title}: {j.Role}" + (j.After.Count > 0 ? $", sau {string.Join(", ", j.After)}" : ""))) + "\n");
            if (b.Tests.Count > 0)
                text.Append($"\n## Kết quả kiểm thử: đạt {b.Tests.Count(t => t.Ok)}/{b.Tests.Count} ca\n" + string.Join("\n", b.Tests.OrderBy(t => t.Ok).Select(t => $"{(t.Ok ? "✓" : "✕")} {t.Req}: {t.Title}" + (t.Note == "" ? "" : $"\nGhi chú: {t.Note}"))) + "\n");
            text.Append($"\n## Yêu cầu của bạn\n{b.Request}");
        }
        var key = text.ToString();
        if (key == _briefKey) return;
        _briefKey = key;
        Write(Office.BriefBox, key);
    }

    void RenderPerson()
    {
        var text = "Bấm vào một nhân vật để xem họ được giao gì, đang làm gì và báo cáo của họ.";
        var log = "";
        var j = _board?.Jobs.FirstOrDefault(x => x.Id == _personJob);
        Office.PersonCard.Visibility = j == null ? Visibility.Collapsed : Visibility.Visible;
        if (j != null)
        {
            var mine = j.Person == "" ? [j] : _board!.Jobs.Where(x => x.Person == j.Person).ToList();
            Office.PersonFace.Background = Art.Face(_scene.ArtOf(j.Id) + (j.State is JobState.Failed or JobState.Blocked ? "_6.png" : j.State == JobState.Done ? "_4.png" : "_1.png"));
            Office.PersonName.Text = j.Person == "" ? j.Role : $"{j.Person}, {j.Role}";
            Office.PersonModel.Text = j.Agent is { } a ? $"{CliLocator.Name(a)} · {j.Model}" + (j.Started == null ? "" : $" · {Clock(j.State == JobState.Working ? j.Worked + (DateTimeOffset.Now - j.Started.Value) : j.Worked)}") : "Chưa bắt đầu";
            var choices = mine.Select(x => new JobChoice(x.Id, $"{StateName(x.State)[..1]} {x.Title}")).ToList();
            if (Office.PersonJobs.ItemsSource is not List<JobChoice> old || !old.SequenceEqual(choices)) Office.PersonJobs.ItemsSource = choices;
            Office.PersonJobs.SelectedItem = choices.First(x => x.Id == j.Id);
            Office.PersonJobs.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            text = $"## {j.Title}\n{StateName(j.State)}" +
                (j.Usd is { } usd ? $" · {Price(usd)}" : "") + (j.CoverFor == "" ? "" : $"\nLàm thay: {j.CoverFor} đang nghỉ") +
                (j.After.Count > 0 ? $"\nLàm sau: {string.Join(", ", j.After)}" : "") + (j.Covers.Count > 0 ? $"\nĐáp ứng yêu cầu: {string.Join(", ", j.Covers)}" : "") +
                (j.Report != "" ? $"\n\n## {(j.State is JobState.Failed or JobState.Blocked ? "Vì sao không làm được" : "Báo cáo")}\n{LiveText.Verdict(LiveText.Message(j.Report))}" : "") +
                (j.Brief != "" ? $"\n\n## Việc được giao\n{j.Brief}" : "");
            lock (_work) if (_work.TryGetValue(j.Id, out var w)) log = w.ToString();
        }
        if (text != _jobKey) { _jobKey = text; _logLength = -1; Write(Office.JobBox, text); }
        if (log.Length != _logLength)
        {
            _logLength = log.Length;
            Office.LogBox.Text = TeamRunner.ShortLinks(log).TrimStart();
            Office.LogBox.ScrollToEnd();
        }
        Office.LogBox.Visibility = Office.LogTitle.Visibility = log == "" ? Visibility.Collapsed : Visibility.Visible;
        Office.LogRow.Height = log == "" ? new(0) : new(2, GridUnitType.Star);
    }
}
