using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AiTeam.Core;
using Microsoft.Win32;

namespace AiTeam;

public partial class MainWindow : Window
{
    class AgentView
    {
        public AgentKind Kind;
        public required CheckBox Enabled;
        public required TextBlock Status;
        public required Button Action;
        public required TextBox Model;
        public required TextBox Live;
        public string? Exe;
        public bool LoggedIn;
        public bool Ready => Exe != null && LoggedIn && Enabled.IsChecked == true;
    }

    readonly Settings _s = Settings.Load();
    readonly Dictionary<AgentKind, AgentView> _agents = [];
    readonly CliRunner _runner;
    CancellationTokenSource? _cts;
    Task? _running;
    Workspace? _pending;
    string? _logFile;

    static readonly Dictionary<AgentKind, Brush> Colors = new()
    {
        [AgentKind.Claude] = Frozen("#E08A63"), [AgentKind.Codex] = Frozen("#4FC3A1"), [AgentKind.Gemini] = Frozen("#7AA7FF")
    };

    static SolidColorBrush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public MainWindow()
    {
        _runner = new CliRunner(k => _exes.GetValueOrDefault(k));
        InitializeComponent();
        foreach (var k in Enum.GetValues<AgentKind>()) AddAgent(k);
        BuilderBox.Items.Add(new ComboBoxItem { Content = "Tự chọn theo việc" });
        foreach (var k in Enum.GetValues<AgentKind>()) BuilderBox.Items.Add(new ComboBoxItem { Content = CliLocator.Name(k) });
        BuilderBox.SelectedIndex = _s.Worker is { } w ? (int)w + 1 : 0;
        LoadCatalog();
        RoundsBox.SelectedIndex = Math.Clamp(_s.Rounds, 0, 3);
        ModeBox.SelectedIndex = Math.Clamp(_s.Mode, 0, 2);
        foreach (var p in _s.KnownProjects()) ProjectBox.Items.Add(p);
        ProjectBox.Text = _s.Project;
        Loaded += async (_, _) => await RefreshAsync();
    }

    ModelCatalog _catalog = ModelCatalog.Default();
    readonly System.Collections.Concurrent.ConcurrentDictionary<AgentKind, HashSet<string>> _models = new();
    static string CatalogFile => Path.Combine(Settings.Dir, "models.json");

    AgentKind? Worker => BuilderBox.SelectedIndex <= 0 ? null : (AgentKind)(BuilderBox.SelectedIndex - 1);

    void LoadCatalog()
    {
        _catalog = ModelCatalog.Default();
        if (File.Exists(CatalogFile))
            try { _catalog = ModelCatalog.FromJson(File.ReadAllText(CatalogFile)); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            { MessageBox.Show($"Bảng nhân sự bị lỗi nên app tạm dùng bảng mặc định:\n{CatalogFile}\n\n{ex.Message}", "Bảng nhân sự"); }
        foreach (var (k, m) in _models) _catalog.Available[k] = m;
        StaffGrid.ItemsSource = _catalog.Staff.Select(s =>
        {
            var p = _catalog.Models.FirstOrDefault(m => m.Agent == s.Agent && m.Id == s.Model);
            var pick = _catalog.Usable(s.Agent, s.Pick);
            return new
            {
                s.Title, Ai = CliLocator.Name(s.Agent), s.Duties,
                Model = pick.Model == null ? $"{s.Model}: không có, dùng mặc định" : pick.ToString(),
                Price = p == null ? "?" : FormattableString.Invariant($"${p.Input} / ${p.Output}")
            };
        }).ToList();
    }

    void EditCatalog_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Settings.Dir);
        if (!File.Exists(CatalogFile)) File.WriteAllText(CatalogFile, ModelCatalog.Default().ToJson());
        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { CatalogFile } });
        StatusText.Text = "Lưu file xong thì bấm Kiểm tra lại. Muốn về mặc định thì xoá file " + CatalogFile;
    }

    // Đọc từ luồng nền nên giữ riêng, không đụng tới control.
    readonly System.Collections.Concurrent.ConcurrentDictionary<AgentKind, string?> _exes = new();

    void AddAgent(AgentKind k)
    {
        var name = CliLocator.Name(k);
        var enabled = new CheckBox { Content = name, IsChecked = !_s.Disabled.Contains(k), Foreground = Colors[k], FontWeight = FontWeights.SemiBold };
        var status = new TextBlock { Text = "Đang kiểm tra…", Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 4) };
        var action = new Button { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(0, 0, 0, 6) };
        var model = new TextBox { Text = _s.Models.GetValueOrDefault(k, ""), ToolTip = "Để trống để app tự chọn model hợp với từng việc. Điền tên model thì mọi việc của AI này đều dùng model đó." };
        System.Windows.Automation.AutomationProperties.SetName(model, "Model của " + name);
        var modelRow = new DockPanel { Margin = new(0, 0, 0, 14) };
        modelRow.Children.Add(new TextBlock { Text = "Ép model", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        modelRow.Children.Add(model);
        foreach (var c in new UIElement[] { enabled, status, action, modelRow }) AgentsPanel.Children.Add(c);

        var live = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Left, AcceptsReturn = true, BorderThickness = new(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top
        };
        System.Windows.Automation.AutomationProperties.SetName(live, "Hoạt động của " + name);
        var col = new DockPanel { Margin = new(6) };
        var head = new TextBlock { Text = name, Foreground = Colors[k], FontWeight = FontWeights.SemiBold, Margin = new(4, 0, 0, 6) };
        DockPanel.SetDock(head, Dock.Top);
        col.Children.Add(head);
        col.Children.Add(live);
        LivePanel.Children.Add(col);

        var v = new AgentView { Kind = k, Enabled = enabled, Status = status, Action = action, Model = model, Live = live };
        action.Click += (_, _) => SetupAgent(v);
        _agents[k] = v;
    }

    async Task RefreshAsync()
    {
        // Khoá nút Chạy: chạy lúc này sẽ thiếu AI chưa kiểm tra xong.
        RefreshButton.IsEnabled = RunButton.IsEnabled = false;
        RunButton.Content = "Đang kiểm tra…";
        await Task.WhenAll(_agents.Values.Select(async v =>
        {
            v.Status.Text = "Đang kiểm tra…";
            v.Exe = await Task.Run(() => CliLocator.Find(v.Kind));
            _exes[v.Kind] = v.Exe;
            v.LoggedIn = v.Exe != null && await Task.Run(() => CliLocator.IsLoggedInAsync(v.Kind, v.Exe));
            if (v.LoggedIn && await Task.Run(() => ModelCatalog.DetectAsync(v.Kind, v.Exe!)) is { } models) _models[v.Kind] = models;
            v.Status.Text = v.Exe == null ? "Chưa có CLI" : v.LoggedIn ? "Sẵn sàng" : "Chưa đăng nhập";
            v.Status.ToolTip = v.Exe;
            v.Action.Content = v.Exe == null ? "Cài CLI" : "Đăng nhập";
            v.Action.Visibility = v.Exe == null || !v.LoggedIn ? Visibility.Visible : Visibility.Collapsed;
        }));
        LoadCatalog();
        RefreshButton.IsEnabled = RunButton.IsEnabled = _cts == null;
        RunButton.Content = "Chạy";
    }

    void SetupAgent(AgentView v)
    {
        if (v.Exe != null)
        {
            var psi = new ProcessStartInfo(v.Exe) { UseShellExecute = true };
            foreach (var a in CliLocator.LoginArgs(v.Kind)) psi.ArgumentList.Add(a);
            Process.Start(psi);
            StatusText.Text = "Đăng nhập trong cửa sổ vừa mở, xong thì bấm Kiểm tra lại.";
            return;
        }
        var id = v.Kind switch { AgentKind.Claude => "Anthropic.ClaudeCode", AgentKind.Codex => "OpenAI.Codex", _ => "Google.AntigravityCLI" };
        if (MessageBox.Show($"Cài {CliLocator.Name(v.Kind)} CLI bằng lệnh:\n\nwinget install --id {id} -e", "Cài CLI",
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        Process.Start(new ProcessStartInfo("cmd.exe", $"/k winget install --id {id} -e") { UseShellExecute = true });
        StatusText.Text = "Cài xong trong cửa sổ vừa mở thì bấm Kiểm tra lại.";
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Chọn thư mục project" };
        if (d.ShowDialog(this) == true) ProjectBox.Text = d.FolderName;
    }

    void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        var mode = (TeamMode)ModeBox.SelectedIndex;
        ModeHint.Text = mode switch
        {
            TeamMode.Company => "Claude Opus làm giám đốc: nghiên cứu project, giao từng việc cho model hợp nhất, rồi nghiệm thu. AI khác hãng review. Xem tab Nhân sự.",
            TeamMode.AskAll => "Mỗi AI đọc project và trả lời riêng để bạn so sánh.",
            _ => "AI được chọn tự làm, không có review."
        };
        RoundsPanel.Visibility = mode == TeamMode.Company ? Visibility.Visible : Visibility.Collapsed;
        BuilderPanel.Visibility = mode == TeamMode.Single ? Visibility.Visible : Visibility.Collapsed;
    }

    void Prompt_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        if (RunButton.IsEnabled) Run_Click(sender, e);
    }

    void SaveSettings()
    {
        _s.Project = ProjectBox.Text.Trim();
        _s.Disabled = _agents.Values.Where(v => v.Enabled.IsChecked != true).Select(v => v.Kind).ToList();
        _s.Models = _agents.Values.Where(v => v.Model.Text.Trim() != "").ToDictionary(v => v.Kind, v => v.Model.Text.Trim());
        _s.Mode = ModeBox.SelectedIndex;
        _s.Worker = Worker;
        _s.Rounds = RoundsBox.SelectedIndex;
        _s.Save();
    }

    async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null || !RunButton.IsEnabled) return;
        var task = PromptBox.Text.Trim();
        var project = ProjectBox.Text.Trim();
        var mode = (TeamMode)ModeBox.SelectedIndex;
        var ready = _agents.Values.Where(v => v.Ready).Select(v => v.Kind).ToList();

        if (task == "") { StatusText.Text = "Hãy nhập việc cần làm."; PromptBox.Focus(); return; }
        if (!Path.IsPathFullyQualified(project) || !Directory.Exists(project)) { StatusText.Text = "Hãy chọn thư mục project có thật."; return; }
        if (ready.Count == 0) { StatusText.Text = "Chưa có AI nào sẵn sàng. Xem cột Thành viên."; return; }
        if (mode == TeamMode.Single && Worker is { } w && !ready.Contains(w)) { StatusText.Text = $"{CliLocator.Name(w)} chưa sẵn sàng."; return; }
        if (_pending != null && !SamePath(_pending.ProjectDir, project))
        {
            StatusText.Text = $"Còn thay đổi chưa xử lý của {_pending.ProjectDir}. Hãy gộp hoặc bỏ trước khi đổi project.";
            return;
        }

        SetRunning(true);
        _cts = new CancellationTokenSource();
        var done = new TaskCompletionSource();
        _running = done.Task;
        Workspace? ws = null;
        try
        {
            _s.Recent = new[] { project }.Concat(_s.Recent).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            SaveSettings();
            if (_pending != null) ws = _pending;
            else if (mode == TeamMode.AskAll) ws = Workspace.Direct(project);
            else if (await Workspace.CanIsolateAsync(project))
            {
                if (await Workspace.HasLocalChangesAsync(project) && MessageBox.Show(
                        "Project có thay đổi chưa commit. Nhóm AI làm trên bản sao của commit gần nhất nên sẽ không thấy các thay đổi đó, " +
                        "và lúc gộp có thể bị xung đột.\n\nVẫn chạy?", "Thay đổi chưa commit", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                { StatusText.Text = "Đã huỷ."; return; }
                StatusText.Text = "Đang tạo bản sao làm việc…";
                ws = await Workspace.CreateIsolatedAsync(project, Path.Combine(Settings.Dir, "worktrees"));
            }
            else
            {
                if (MessageBox.Show("Project này chưa có git (hoặc chưa có commit nào), nên AI sẽ sửa thẳng vào thư mục:\n\n" + project +
                        "\n\nApp không hoàn tác được. Vẫn chạy?", "Không có git", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                { StatusText.Text = "Đã huỷ."; return; }
                ws = Workspace.Direct(project);
            }

            Directory.CreateDirectory(Path.Combine(Settings.Dir, "nhat-ky"));
            _logFile = Path.Combine(Settings.Dir, "nhat-ky", $"{DateTime.Now:yyyyMMdd-HHmmss}.md");
            foreach (var v in _agents.Values) v.Live.Clear();
            Tabs.SelectedIndex = 0;
            AddStage("Bạn", task);
            var absent = _agents.Values.Where(v => v.Enabled.IsChecked == true && !v.Ready).Select(v => CliLocator.Name(v.Kind)).ToList();
            if (mode != TeamMode.Single && absent.Count > 0) AddStage("Vắng mặt", string.Join(", ", absent) + " chưa sẵn sàng nên không tham gia lượt này.");
            StatusText.Text = "Nhóm đang làm việc…";

            var opt = new TeamOptions(mode, Worker, ready, RoundsBox.SelectedIndex, _s.Models, null, _catalog);
            var team = new TeamRunner(_runner,
                (k, ev) => Dispatcher.BeginInvoke(() => AddLive(k, ev)),
                (t, b) => Dispatcher.Invoke(() => AddStage(t, b)));
            var token = _cts.Token;
            var r = await Task.Run(() => team.RunAsync(task, ws, opt, token));
            var label = r.Outcome switch
            {
                Outcome.Approved => "Đạt", Outcome.NotApproved => "Chưa đạt review", Outcome.NotReviewed => "Chưa được review",
                Outcome.Failed => "Thất bại", _ => "Xong"
            };
            AddStage("Kết quả: " + label, r.Summary);
            StatusText.Text = $"{label}. {r.Summary}";
            if (r.Outcome != Outcome.Failed) PromptBox.Clear();
        }
        catch (OperationCanceledException) { AddStage("Đã dừng", "Bạn đã dừng nhóm."); StatusText.Text = "Đã dừng."; }
        catch (Exception ex) { AddStage("Lỗi", ex.Message); StatusText.Text = "Lỗi: " + ex.Message; }
        finally
        {
            try { if (ws is { Isolated: true }) await ShowPendingAsync(ws); }
            catch (Exception ex) { StatusText.Text = "Không đọc được thay đổi: " + ex.Message; }
            _cts.Dispose();
            _cts = null;
            SetRunning(false);
            done.SetResult();
        }
    }

    static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    void SetRunning(bool on)
    {
        RunButton.IsEnabled = BrowseButton.IsEnabled = ProjectBox.IsEnabled = RefreshButton.IsEnabled = !on;
        ApplyButton.IsEnabled = DiscardButton.IsEnabled = !on;
        StopButton.IsEnabled = on;
    }

    void Stop_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Đang dừng…";
        _cts?.Cancel();
    }

    async Task ShowPendingAsync(Workspace ws)
    {
        var diff = await ws.DiffAsync();
        if (diff.Length == 0)
        {
            await ws.RemoveAsync();
            ClearPending();
            return;
        }
        _pending = ws;
        var files = diff.Split('\n').Count(l => l.StartsWith("diff --git "));
        PendingText.Text = $"{files} file thay đổi, chưa gộp vào project. Có thể nhắn tiếp để nhóm sửa thêm.";
        DiffInfo.Text = $"Bản sao làm việc: {ws.WorkDir}";
        PendingBar.Visibility = Visibility.Visible;
        ShowDiff(diff);
    }

    void ClearPending()
    {
        _pending = null;
        PendingBar.Visibility = Visibility.Collapsed;
        DiffBox.Document.Blocks.Clear();
        DiffInfo.Text = "Chưa có thay đổi.";
    }

    void ShowDiff(string diff)
    {
        const int max = 4000;
        var lines = diff.Split('\n');
        var p = new Paragraph { Margin = new(0) };
        foreach (var raw in lines.Take(max))
        {
            var l = raw.TrimEnd('\r');
            var run = new Run(l + "\n");
            if (l.StartsWith("diff --git ")) { run.FontWeight = FontWeights.Bold; run.Foreground = Colors[AgentKind.Gemini]; }
            else if (l.StartsWith('+')) run.Foreground = Colors[AgentKind.Codex];
            else if (l.StartsWith('-')) run.Foreground = Colors[AgentKind.Claude];
            p.Inlines.Add(run);
        }
        if (lines.Length > max) p.Inlines.Add(new Run($"… còn {lines.Length - max} dòng, xem trong bản sao làm việc."));
        DiffBox.Document = new FlowDocument(p) { PageWidth = 1600, FontFamily = DiffBox.FontFamily, FontSize = DiffBox.FontSize, TextAlignment = TextAlignment.Left };
    }

    async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_pending is not { } ws || _cts != null) return;
        SetRunning(true); StopButton.IsEnabled = false;
        try
        {
            var err = await ws.ApplyAsync();
            if (err != null)
            {
                StatusText.Text = "Chưa gộp được, project vẫn giữ nguyên.";
                MessageBox.Show("Không gộp được, project vẫn giữ nguyên:\n\n" + err, "Gộp thay đổi", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ClearPending();
            AddStage("Đã gộp", $"Thay đổi đã vào {ws.ProjectDir}. App không commit, bạn xem lại rồi tự commit.");
            StatusText.Text = "Đã gộp vào project, chưa commit.";
            await ws.RemoveAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { SetRunning(false); }
    }

    async void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (_pending is not { } ws || _cts != null) return;
        if (MessageBox.Show("Xoá toàn bộ thay đổi nhóm AI vừa làm? Project gốc không bị ảnh hưởng.", "Bỏ thay đổi",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        SetRunning(true); StopButton.IsEnabled = false;
        try { await ws.RemoveAsync(); ClearPending(); StatusText.Text = "Đã bỏ thay đổi."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { SetRunning(false); }
    }

    void AddStage(string title, string body)
    {
        var p = new Paragraph { Margin = new(8, 8, 8, 4) };
        var head = new Run(title + "\n") { FontWeight = FontWeights.SemiBold, FontSize = 15 };
        foreach (var k in Enum.GetValues<AgentKind>()) if (title.Contains(CliLocator.Name(k))) head.Foreground = Colors[k];
        p.Inlines.Add(head);
        p.Inlines.Add(new Run(body));
        TeamLog.Document.Blocks.Add(p);
        TeamLog.ScrollToEnd();
        if (_logFile == null) return;
        try { File.AppendAllText(_logFile, $"## {title}\n\n{body}\n\n"); } catch (IOException) { }
    }

    void AddLive(AgentKind k, AgentEvent ev)
    {
        var box = _agents[k].Live;
        box.AppendText(ev.Kind switch
        {
            EventKind.Tool => $"\n› {ev.Text}\n", EventKind.Info => $"\n[{ev.Text}]\n", EventKind.Error => $"\nLỗi: {ev.Text}\n", _ => ev.Text
        });
        box.ScrollToEnd();
    }

    bool _closing;
    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing) return;
        if (_cts != null)
        {
            e.Cancel = true;
            if (MessageBox.Show("Nhóm AI đang làm việc. Dừng và thoát?", "Thoát", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _cts?.Cancel();
            if (_running != null) await _running;
            _closing = true;
            await Dispatcher.BeginInvoke(Close);
            return;
        }
        if (_pending != null && MessageBox.Show(
                $"Còn thay đổi chưa gộp. Nếu thoát, bản sao vẫn nằm ở:\n{_pending.WorkDir}\n\nThoát?", "Thoát", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        { e.Cancel = true; return; }
        SaveSettings();
    }
}
