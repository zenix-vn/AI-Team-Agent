using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AiTeam.Core;

namespace AiTeam.Office;

/// <summary>Ảnh nhân vật, phòng và icon, nạp một lần rồi dùng lại.</summary>
static class Art
{
    static readonly Dictionary<string, ImageSource?> Cache = [];

    public static ImageSource? Get(string file)
    {
        if (Cache.TryGetValue(file, out var known)) return known;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new($"pack://application:,,,/Assets/office/{file}");
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            return Cache[file] = img;
        }
        catch (System.IO.IOException) { return Cache[file] = null; }
    }

    /// <summary>Người thứ hai cùng chức vụ dùng nhân vật khác, nếu có. Chức vụ tự thêm thì dùng nhân vật kỹ sư.</summary>
    public static string Person(string staff, int nth)
    {
        if (nth % 2 == 1 && Get($"{staff}_b_1.png") != null) return staff + "_b";
        return Get($"{staff}_1.png") != null ? staff : nth % 2 == 1 ? "dev_b" : "dev";
    }

    /// <summary>Chân dung cắt từ ảnh nhân vật.</summary>
    public static Brush? Face(string file) => Get(file) is { } img ? new ImageBrush(img) { Viewbox = new(0.13, 0.02, 0.7, 0.7) } : null;

    public static readonly Brush Ink = Frozen("#3B2A4A"), Paper = Frozen("#FFFBF2");

    public static Brush Frozen(string color)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        b.Freeze();
        return b;
    }
}

/// <summary>
/// Văn phòng công ty: sáu phòng, mỗi nhân viên là một nhân vật ngồi bàn. Khung cảnh chỉ vẽ lại điều CompanyBoard đang nói,
/// nên nhân vật gõ phím nghĩa là một AI đang chạy thật.
/// </summary>
sealed class OfficeScene : Viewbox
{
    const double RoomW = 492, RoomH = 328, Gap = 14, Edge = 16;
    const int MaxPeople = 6;

    static readonly (string Dept, string Room, string Sign)[] Plan =
    [
        ("Ban giám đốc", "director", "#1F7A7A"), ("Phòng Phân tích", "analysis", "#C98A12"), ("Phòng Thiết kế", "design", "#D9574A"),
        ("Phòng Kỹ thuật", "engineering", "#3C6FC4"), ("Phòng Kiểm định", "qa", "#2F9166"), ("Phòng Tài liệu", "docs", "#8259B8")
    ];

    /// <summary>Một người (hoặc một việc chưa có người nhận) và mọi việc của họ.</summary>
    sealed record Cast(string Key, string StaffId, string Art, string Name, Job? Job, string? Away = null);

    readonly Canvas _stage = new() { Width = 3 * RoomW + 2 * Gap + 2 * Edge, Height = 2 * RoomH + Gap + 2 * Edge };
    readonly Canvas _effects = new() { IsHitTestVisible = false };
    readonly Room[] _rooms;
    readonly Dictionary<string, JobState> _states = [];
    readonly DispatcherTimer _beat = new() { Interval = TimeSpan.FromMilliseconds(280) };
    CompanyBoard? _board;
    int _tick;

    /// <summary>Bấm vào một nhân vật. Tham số là mã việc họ đang giữ.</summary>
    public event Action<string>? Picked;

    public OfficeScene()
    {
        Stretch = Stretch.Uniform;
        _stage.Children.Add(new Border
        {
            Width = _stage.Width, Height = _stage.Height, CornerRadius = new(26), Background = Art.Ink, BorderBrush = Art.Frozen("#5A4570"), BorderThickness = new(4)
        });
        _rooms = Plan.Select((p, i) =>
        {
            var room = new Room(p.Dept, p.Room, p.Sign, key => Picked?.Invoke(key));
            Canvas.SetLeft(room, Edge + i % 3 * (RoomW + Gap));
            Canvas.SetTop(room, Edge + i / 3 * (RoomH + Gap));
            _stage.Children.Add(room);
            return room;
        }).ToArray();
        _effects.Width = _stage.Width;
        _effects.Height = _stage.Height;
        _stage.Children.Add(_effects);
        Child = _stage;
        _beat.Tick += (_, _) => { _tick++; foreach (var r in _rooms) r.Beat(_tick); };
        IsVisibleChanged += (_, _) => { if (IsVisible && !Effects.Calm) _beat.Start(); else _beat.Stop(); };
    }

    public string ArtOf(string job) => _rooms.Select(r => r.ArtOf(job)).FirstOrDefault(a => a != null) ?? "dev";

    static int RoomOf(string dept) => Math.Max(0, Array.FindIndex(Plan, p => p.Dept == dept) is var i && i < 0 ? 3 : i);

    /// <summary>Away: chức vụ đang nghỉ và lời nhắn trên bàn, ví dụ "nghỉ ốm, về lúc 15:30".</summary>
    public void Show(CompanyBoard? board, IReadOnlyList<Staff> staff, string? selected, IReadOnlyDictionary<string, string> away)
    {
        var fresh = _board == null || board == null || board.Started != _board.Started;
        if (fresh) { _states.Clear(); _effects.Children.Clear(); }
        var delivered = board?.Stage == CompanyStage.Delivered && _board?.Stage != CompanyStage.Delivered && !fresh;
        _board = board;

        var casts = Casts(board, staff, away);
        for (var i = 0; i < _rooms.Length; i++) _rooms[i].Seat(casts.Where(c => c.Room == i).Select(c => c.Who).ToList(), selected, board);

        // Vừa làm xong thì ăn mừng và chuyển hồ sơ sang phòng tiếp theo.
        foreach (var job in board?.Jobs ?? [])
        {
            var before = _states.GetValueOrDefault(job.Id, JobState.Waiting);
            _states[job.Id] = job.State;
            if (fresh || before == job.State || job.State != JobState.Done) continue;
            var from = Spot(RoomOf(job.Dept), job.Id);
            Effects.Confetti(_effects, from, 14);
            var next = RoomOf(NextDept(job, board!));
            if (next != RoomOf(job.Dept)) Effects.Paper(_effects, from, Spot(next, null), (Color)ColorConverter.ConvertFromString(Plan[RoomOf(job.Dept)].Sign));
        }
        if (delivered) for (var i = 0; i < _rooms.Length; i++) Effects.Confetti(_effects, Spot(i, null), 40);
    }

    static string NextDept(Job job, CompanyBoard board) => job.Id[0] switch
    {
        'P' when job.Dept == "Ban giám đốc" && board.Stage is CompanyStage.Reception or CompanyStage.Intake => "Phòng Phân tích",
        'P' when job.Dept == "Ban giám đốc" => board.Skipped.Contains(CompanyStage.Design) ? "Phòng Kỹ thuật" : "Phòng Thiết kế",
        'P' or 'C' => "Ban giám đốc",
        'D' => "Phòng Kỹ thuật",
        'K' or 'V' => "Ban giám đốc",
        'N' => "Phòng Tài liệu",
        _ when job.Dept == "Phòng Thiết kế" && board.Stage is CompanyStage.Design => "Ban giám đốc",
        _ when board.Stage == CompanyStage.Slicing => "Phòng Kỹ thuật",
        _ => "Phòng Kiểm định"
    };

    Point Spot(int room, string? job)
    {
        var p = _rooms[room].Where(job);
        return new(Canvas.GetLeft(_rooms[room]) + p.X, Canvas.GetTop(_rooms[room]) + p.Y);
    }

    static List<(int Room, Cast Who)> Casts(CompanyBoard? board, IReadOnlyList<Staff> staff, IReadOnlyDictionary<string, string> away)
    {
        var list = new List<(int, Cast)>();
        var seen = new Dictionary<string, List<string>>(); // chức vụ -> những người đã gặp
        foreach (var group in (board?.Jobs ?? []).GroupBy(j => j.Person != "" ? j.Person : "job:" + j.Id))
        {
            var job = group.LastOrDefault(j => j.Active) ?? group.Last();
            var id = job.Staff;
            if (!seen.TryGetValue(id, out var people)) seen[id] = people = [];
            people.Add(group.Key);
            list.Add((RoomOf(job.Dept), new(group.Key, id, Art.Person(id, people.Count - 1), job.Person, job, job.Active || job.Person == "" ? null : away.GetValueOrDefault(id))));
        }
        // Người đang rảnh vẫn có mặt để văn phòng không trống.
        foreach (var s in staff.Where(s => !seen.ContainsKey(s.Id)).OrderBy(s => away.ContainsKey(s.Id) ? 0 : 1))
        {
            var room = RoomOf(s.Dept);
            if (list.Count(x => x.Item1 == room) < (board == null ? MaxPeople : 3)) list.Add((room, new("idle:" + s.Id, s.Id, Art.Person(s.Id, 0), s.Title, null, away.GetValueOrDefault(s.Id))));
        }
        return list;
    }

    // ---- Một phòng ----

    sealed class Room : Canvas
    {
        readonly TextBlock _count = new() { FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        readonly Border _countBox;
        readonly List<Worker> _workers = [];
        readonly Action<string> _pick;

        public Room(string dept, string room, string color, Action<string> pick)
        {
            _pick = pick;
            Width = RoomW;
            Height = RoomH;
            Children.Add(new Border
            {
                Width = RoomW, Height = RoomH, CornerRadius = new(14),
                Background = Art.Get($"room_{room}.jpg") is { } img ? new ImageBrush(img) { Stretch = Stretch.UniformToFill } : Art.Frozen(color)
            });
            var paint = Art.Frozen(color);
            var sign = new StackPanel { Orientation = Orientation.Horizontal };
            sign.Children.Add(new Border
            {
                Background = paint, BorderBrush = Art.Ink, BorderThickness = new(3), CornerRadius = new(12), Padding = new(12, 1, 12, 1),
                Child = Heading(dept, 21, Brushes.White)
            });
            _countBox = new() { Background = Art.Ink, CornerRadius = new(12), Padding = new(10, 1, 10, 2), Margin = new(6, 0, 0, 0), Child = _count, Visibility = Visibility.Collapsed };
            sign.Children.Add(_countBox);
            SetLeft(sign, 10);
            SetTop(sign, 8);
            SetZIndex(sign, 50);
            Children.Add(sign);
        }

        public string? ArtOf(string job) => _workers.FirstOrDefault(w => w.Holds(job))?.Look;

        public Point Where(string? job)
        {
            var w = _workers.FirstOrDefault(w => w.Holds(job));
            return w == null ? new(RoomW / 2, RoomH * 0.55) : new(GetLeft(w) + w.Width / 2, GetTop(w) + w.Height * 0.45);
        }

        public void Beat(int tick) { for (var i = 0; i < _workers.Count; i++) _workers[i].Beat(tick + i * 3); }

        public void Seat(List<Cast> all, string? selected, CompanyBoard? board)
        {
            // Đông quá thì ưu tiên người đang làm.
            var casts = all.Count <= MaxPeople ? all : all.OrderBy(c => c.Job?.Active == true ? 0 : c.Job != null ? 1 : 2).Take(MaxPeople).ToList();
            var jobs = all.Where(c => c.Job != null).ToList();
            var working = jobs.Count(c => c.Job!.Active);
            _count.Text = working > 0 ? $"{working} đang làm" + (all.Count > casts.Count ? $"  +{all.Count - casts.Count}" : "") : jobs.Count > 0 && jobs.All(c => c.Job!.State == JobState.Done) ? "✓ xong việc" : "";
            _countBox.Visibility = _count.Text == "" ? Visibility.Collapsed : Visibility.Visible;

            var before = _workers.Count;
            foreach (var gone in _workers.Where(w => casts.All(c => c.Key != w.Key)).ToList()) { _workers.Remove(gone); Children.Remove(gone); }
            var changed = _workers.Count != before;
            foreach (var c in casts)
            {
                var w = _workers.FirstOrDefault(w => w.Key == c.Key);
                if (w == null)
                {
                    var me = w = new(c.Key);
                    me.Click += (_, _) => { if (me.JobId is { } id) _pick(id); };
                    _workers.Add(me);
                    Children.Add(me);
                    changed = true;
                    Effects.Pop(me);
                }
                w.Update(c, selected != null && c.Job?.Id == selected, board, casts.Count);
            }
            _workers.Sort((a, b) => casts.FindIndex(c => c.Key == a.Key).CompareTo(casts.FindIndex(c => c.Key == b.Key)));
            if (changed) Arrange();
        }

        void Arrange()
        {
            var n = _workers.Count;
            var back = n <= 3 ? 0 : n / 2;
            for (var i = 0; i < n; i++)
            {
                var inBack = i < back;
                var row = inBack ? back : n - back;
                var at = inBack ? i : i - back;
                var size = n switch { 1 => 200, 2 => 194, 3 => 166, _ => inBack ? 126 : 142 };
                var slot = (RoomW - 16) / row;
                _workers[i].Fit(size, Math.Min(slot - 6, 250), back == 0);
                SetLeft(_workers[i], 8 + slot * at + (slot - _workers[i].Width) / 2);
                SetTop(_workers[i], (inBack ? RoomH - 128 : RoomH - 6) - _workers[i].Height);
                SetZIndex(_workers[i], inBack ? 1 : 10);
            }
        }
    }

    static TextBlock Heading(string text, double size, Brush color)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.Bold, Foreground = color, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFont");
        return t;
    }

    // ---- Một nhân viên ----

    sealed class Worker : ButtonBase
    {
        static readonly ControlTemplate Bare = new(typeof(Worker)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        static readonly DropShadowEffect Glow = Frozen(new() { Color = Color.FromRgb(255, 214, 64), BlurRadius = 26, ShadowDepth = 0, Opacity = 1 });
        static readonly DropShadowEffect Hover = Frozen(new() { Color = Colors.White, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.9 });
        static DropShadowEffect Frozen(DropShadowEffect e) { e.Freeze(); return e; }

        readonly Image _body = new() { RenderTransformOrigin = new(0.5, 1), VerticalAlignment = VerticalAlignment.Bottom };
        readonly TextBlock _name = Heading("", 18, Art.Ink), _task = new() { FontSize = 15, Foreground = Art.Ink, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
        readonly TextBlock _talk = new() { FontSize = 17, Foreground = Art.Ink, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 47, TextAlignment = TextAlignment.Center };
        readonly Ellipse _dot = new() { Width = 11, Height = 11, Margin = new(0, 0, 6, 0), Stroke = Art.Ink, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel _bubble = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
        readonly Border _plate;
        readonly ContentControl _emote = new() { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Focusable = false };
        string _art = "", _mood = "";
        int _pose = 5, _party;
        readonly int _desk;
        bool _roomy = true, _selected;

        public string Key { get; }
        public string? JobId { get; private set; }
        public string Look => _art;

        public Worker(string key)
        {
            Key = key;
            _desk = key.Sum(ch => ch) % 6 + 1;
            Template = Bare;
            FocusVisualStyle = null;
            _name.TextTrimming = _talk.TextTrimming;
            RenderOptions.SetBitmapScalingMode(_body, BitmapScalingMode.HighQuality);
            _bubble.Children.Add(new Border { Background = Art.Paper, BorderBrush = Art.Ink, BorderThickness = new(2.5), CornerRadius = new(13), Padding = new(10, 4, 10, 5), Child = _talk });
            _bubble.Children.Add(new Polygon
            {
                Points = [new(0, 0), new(18, 0), new(9, 11)], Fill = Art.Paper, Stroke = Art.Ink, StrokeThickness = 2.5, Margin = new(0, -3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center
            });
            var who = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center };
            who.Children.Add(_dot);
            who.Children.Add(_name);
            var lines = new StackPanel();
            lines.Children.Add(who);
            lines.Children.Add(_task);
            _plate = new()
            {
                Background = Art.Paper, BorderBrush = Art.Ink, BorderThickness = new(2.5), CornerRadius = new(11), Padding = new(8, 0, 8, 2),
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Child = lines
            };
            var g = new Grid { Background = Brushes.Transparent };
            g.Children.Add(_body);
            g.Children.Add(_plate);
            g.Children.Add(_emote);
            g.Children.Add(_bubble);
            Content = g;
            if (Effects.Calm) return;
            // Nhịp thở, mỗi người một nhịp hơi khác nhau.
            var breath = new ScaleTransform(1, 1);
            _body.RenderTransform = breath;
            breath.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.018, TimeSpan.FromMilliseconds(1100 + Math.Abs(key.GetHashCode()) % 500))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        }

        public bool Holds(string? job) => job != null && JobId == job;

        public void Fit(double size, double width, bool roomy)
        {
            _roomy = roomy;
            Width = Math.Max(width, size);
            Height = size + (roomy ? 84 : 20);
            _body.Width = _body.Height = size;
            _body.Margin = new(0, 0, 0, roomy ? 22 : 18);
            _plate.MaxWidth = width;
            _bubble.Margin = new(0, 0, 0, size + (roomy ? 18 : 6));
            _bubble.MaxWidth = width;
            _emote.Margin = new(0, roomy ? 64 : 4, (Width - size) / 2 + 2, 0);
            _name.FontSize = roomy ? size > 180 ? 18 : 16 : 15;
            _task.FontSize = roomy ? 15 : 13;
        }

        public void Update(Cast c, bool selected, CompanyBoard? board, int crowd)
        {
            var j = c.Job;
            JobId = j?.Id;
            _art = c.Art;
            _selected = selected;
            _name.Text = (c.Name != "" ? c.Name : $"{j?.Id} đang chờ") + (j is { CoverFor: not "" } && c.Away == null ? " (thay)" : "");
            _task.Text = c.Away is { } away ? away[(away.IndexOf(',') + 1)..].Trim().Replace("về lúc", "về") : j == null ? "" : j.Planned && j.Person != "" ? $"{j.Id}. {j.Title}" : j.Title;
            _task.Visibility = _task.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            _dot.SetResourceReference(Shape.FillProperty, j?.Agent is { } a ? "Agent" + a : "MutedBrush");
            _dot.Visibility = j?.Agent == null ? Visibility.Collapsed : Visibility.Visible;

            // Giám đốc đứng ra mời khách khi công ty chờ khách quyết định.
            var asks = j != null && j.Dept == "Ban giám đốc" && !j.Active && board?.Stage is CompanyStage.Approval or CompanyStage.DesignApproval or CompanyStage.ClientReview;
            var mood = c.Away != null ? "absent" : asks ? "alert" : j?.State switch
            {
                JobState.Working => "typing", JobState.Merging => "merge", JobState.Done => "done", JobState.Failed or JobState.Blocked => "failed", JobState.Waiting => "wait", _ => "idle"
            };
            if (mood != _mood)
            {
                if (mood == "done" && _mood is "typing" or "merge") _party = 14;
                _mood = mood;
                _emote.Content = mood switch
                {
                    "typing" when crowd > 3 => Effects.Emote("typing"), "merge" => Effects.Emote("merge"), "done" => Effects.Emote("done"),
                    "alert" or "failed" => Effects.Emote("alert"), "idle" => Effects.Emote("coffee"), _ => null
                };
                Pose();
            }
            var talk = c.Away != null ? "" : asks ? board!.Stage switch { CompanyStage.Approval => "Mời sếp duyệt!", CompanyStage.DesignApproval => "Mời sếp xem giao diện!", _ => "Mời sếp nghiệm thu!" } : j is { Active: true } ? j.Activity : "";
            _talk.Text = talk;
            _bubble.Visibility = talk != "" && (_roomy || asks) && talk != "" ? Visibility.Visible : Visibility.Collapsed;
            _body.Opacity = mood == "wait" ? 0.82 : 1;
            var spoken = c.Away != null ? $"{_name.Text}, {c.Away}" : $"{_name.Text}{(j == null ? ", đang rảnh" : $", {j.Role}, {_task.Text}, {State(j.State)}")}";
            AutomationProperties.SetName(this, spoken);
            ToolTip = c.Away != null ? spoken + "\nXem lịch nghỉ trong hồ sơ dự án" : j == null ? $"{c.Name}: đang rảnh" : $"{spoken}{(j.Activity == "" ? "" : "\n" + j.Activity)}\nBấm để xem chi tiết";
            Cursor = j == null ? null : System.Windows.Input.Cursors.Hand;
            Light();
        }

        void Light() => _body.Effect = _selected ? Glow : JobId != null && (IsMouseOver || IsKeyboardFocused) ? Hover : null;
        protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs e) { base.OnMouseEnter(e); Light(); }
        protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { base.OnMouseLeave(e); Light(); }
        protected override void OnGotKeyboardFocus(System.Windows.Input.KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); Light(); }
        protected override void OnLostKeyboardFocus(System.Windows.Input.KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); Light(); }

        /// <summary>Tư thế trong tờ ảnh: 1 và 2 gõ phím, 3 suy nghĩ, 4 ăn mừng, 5 uống cà phê, 6 lo lắng.</summary>
        void Pose(int tick = 0)
        {
            _pose = _mood switch
            {
                "typing" => tick % 26 > 20 ? 3 : tick % 2 + 1, "merge" => 3, "failed" => 6, "alert" => 4, "done" => _party > 0 ? 4 : 5, _ => 5
            };
            // Người nghỉ để lại bàn trống, mỗi người một món đồ khác nhau.
            _body.Source = Art.Get(_mood == "absent" ? $"absent_{_desk}.png" : $"{_art}_{_pose}.png");
        }

        public void Beat(int tick)
        {
            if (_party > 0) _party--;
            Pose(tick);
        }

        static string State(JobState s) => s switch
        {
            JobState.Working => "đang làm", JobState.Merging => "đang ghép", JobState.Done => "xong", JobState.Failed => "không làm được",
            JobState.Blocked => "bị kẹt", JobState.Canceled => "đã dừng", _ => "đang chờ"
        };

        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new WorkerPeer(this);

        sealed class WorkerPeer(Worker owner) : System.Windows.Automation.Peers.ButtonBaseAutomationPeer(owner), System.Windows.Automation.Provider.IInvokeProvider
        {
            protected override string GetClassNameCore() => "Button";
            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => System.Windows.Automation.Peers.AutomationControlType.Button;
            public override object GetPattern(System.Windows.Automation.Peers.PatternInterface p) => p == System.Windows.Automation.Peers.PatternInterface.Invoke ? this : base.GetPattern(p);
            public void Invoke() => ((Worker)Owner).Dispatcher.BeginInvoke(((Worker)Owner).OnClick);
        }
    }
}
