using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using AiTeam.Core;
using AiTeam.Views;
using Microsoft.Win32;

namespace AiTeam;

/// <summary>Khung cửa sổ, thành viên AI, nhân sự và cài đặt. Chạy nhóm nằm ở WorkPage.cs, các trang khác ở *Page(s).cs.</summary>
public partial class MainWindow : Window
{
    class AgentView
    {
        public AgentKind Kind;
        public required CheckBox Enabled;
        public required TextBlock Status, Side;
        public required Button Action;
        public required TextBox Model, Live;
        public string? Exe;
        public bool LoggedIn;
        public bool Ready => Exe != null && LoggedIn && Enabled.IsChecked == true;
    }

    readonly Settings _s = Settings.Load();
    readonly Dictionary<AgentKind, AgentView> _agents = [];
    readonly CliRunner _runner;
    ModelCatalog _catalog = ModelCatalog.Default();
    readonly ConcurrentDictionary<AgentKind, HashSet<string>> _models = new();
    // Đọc từ luồng nền nên giữ riêng, không đụng tới control.
    readonly ConcurrentDictionary<AgentKind, string?> _exes = new();
    bool _checking;

    static string CatalogFile => Path.Combine(Settings.Dir, "models.json");
    AgentKind? Worker => BuilderBox.SelectedIndex <= 0 ? null : (AgentKind)(BuilderBox.SelectedIndex - 1);

    public MainWindow()
    {
        Theme.Apply(_s.Theme);
        _runner = new CliRunner(k => _exes.GetValueOrDefault(k));
        InitializeComponent();
        Ui.OnError = Report;
        SetupDesign();
        foreach (var k in Enum.GetValues<AgentKind>()) AddAgent(k);
        BuilderBox.Items.Add(new ComboBoxItem { Content = "Tự chọn AI theo việc" });
        foreach (var k in Enum.GetValues<AgentKind>()) BuilderBox.Items.Add(new ComboBoxItem { Content = CliLocator.Name(k) });
        BuilderBox.SelectedIndex = _s.Worker is { } w ? (int)w + 1 : 0;
        InitializePreferences();
        RoundsBox.SelectedIndex = Math.Clamp(_s.Rounds, 0, 3);
        ParallelBox.SelectedIndex = Math.Clamp(_s.Parallel, 1, 8) - 1;
        ApproveBox.IsChecked = _s.ApprovePlan;
        ModeBox.SelectedIndex = Math.Clamp(_s.Mode, 0, 2);
        InitializeProjects();
        SetupProgress();
        SetupCompany();
        SetupHandbook();
        SetupUpdates();
        UpdateControls();
        StartTelegram();

        SystemEvents.UserPreferenceChanged += SystemThemeChanged;
        Closed += (_, _) => { SystemEvents.UserPreferenceChanged -= SystemThemeChanged; _pending?.Dispose(); _bot?.Dispose(); };
        Loaded += async (_, _) => await Task.WhenAll(RefreshAsync(), RestoreAsync());
    }

    void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_s.Theme is not ("Light" or "Dark")) Dispatcher.BeginInvoke(() => Theme.Apply(_s.Theme));
    }

    void Navigate_Checked(object sender, RoutedEventArgs e)
    {
        if (Pages == null) return;
        var index = Nav.Children.IndexOf((UIElement)sender);
        for (var i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        // Chỉ những trang làm việc trên một dự án mới cần thanh chọn dự án.
        ShowProjectBar();
    }

    void AddAgent(AgentKind k)
    {
        var name = CliLocator.Name(k);
        var enabled = new CheckBox { Content = "Tham gia", IsChecked = !_s.Disabled.Contains(k) };
        enabled.Style = (Style)SettingsHost.Resources["ParticipationSwitch"];
        var status = Ui.Text("", 13, true);
        var action = new Button();
        var model = new TextBox { Text = _s.Models.GetValueOrDefault(k, "") };

        var side = new TextBlock { Margin = new(0, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        TopStatus.Children.Add(side);

        var live = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Left, AcceptsReturn = true, BorderThickness = new(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Background = System.Windows.Media.Brushes.Transparent
        };
        live.SetResourceReference(ForegroundProperty, "TextBrush");
        AutomationProperties.SetName(live, "Hoạt động của " + name);
        var head = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new(12, 10, 0, 4) };
        head.SetResourceReference(TextBlock.ForegroundProperty, "Agent" + k);
        var column = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        column.Children.Add(head);
        column.Children.Add(live);
        var frame = new Border { Child = column, Margin = new(5, 0, 5, 0) };
        frame.SetResourceReference(StyleProperty, "Card");
        frame.Padding = new(0);
        LivePanel.Children.Add(frame);

        var v = new AgentView { Kind = k, Enabled = enabled, Status = status, Side = side, Action = action, Model = model, Live = live };
        action.Click += (_, _) => Guard(() => SetupAgent(v));
        enabled.Click += (_, _) => { ShowAgent(v, _checking); Guard(SaveSettings); };
        _agents[k] = v;
        ShowAgent(v, checking: true);
    }

    void ShowAgent(AgentView v, bool checking = false)
    {
        var off = v.Enabled.IsChecked != true;
        var (text, brush) = checking ? ("Đang kiểm tra…", "MutedBrush") : v.Exe == null ? ("Chưa cài CLI", "DangerBrush")
            : !v.LoggedIn ? ("Chưa đăng nhập", "WarningBrush") : off ? ("Đang tắt", "MutedBrush")
            : _leaves.Out(v.Kind) is { } leave ? ($"{LeaveBook.Why(leave.Reason).Split(',')[0]}, {_leaves.When(leave)}", "WarningBrush") : ("Sẵn sàng", "ReadyBrush");
        v.Status.Text = text;
        v.Status.SetResourceReference(TextBlock.ForegroundProperty, brush);
        v.Status.ToolTip = v.Exe;
        v.Side.Inlines.Clear();
        var dot = new Run("●  ");
        dot.SetResourceReference(TextElement.ForegroundProperty, brush);
        v.Side.Inlines.Add(dot);
        v.Side.Inlines.Add(new Run(v.Kind.ToString()));
        v.Side.ToolTip = $"{CliLocator.Name(v.Kind)}: {text}";
        AutomationProperties.SetName(v.Side, (string)v.Side.ToolTip);
        v.Action.Content = v.Exe == null ? "Cài CLI" : "Đăng nhập";
        v.Action.Visibility = !checking && (v.Exe == null || !v.LoggedIn) ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task RefreshAsync()
    {
        // Khoá nút Chạy: chạy lúc này sẽ thiếu AI chưa kiểm tra xong.
        if (_checking || _cts != null) return;
        _checking = true;
        UpdateControls();
        try
        {
            if (!_catalogReady) await LoadCatalog();
            if (!IsLoaded) return;
            await Task.WhenAll(_agents.Values.Select(async v =>
            {
                ShowAgent(v, checking: true);
                v.Exe = await Task.Run(() => CliLocator.Find(v.Kind));
                if (!IsLoaded) return;
                _exes[v.Kind] = v.Exe;
                v.LoggedIn = v.Exe != null && await Task.Run(() => CliLocator.IsLoggedInAsync(v.Kind, v.Exe));
                if (v.LoggedIn && await Task.Run(() => ModelCatalog.DetectAsync(v.Kind, v.Exe!)) is { } models) _models[v.Kind] = models;
                if (IsLoaded) ShowAgent(v);
            }));
            if (IsLoaded) await LoadCatalog();
        }
        catch (Exception ex) { Report(ex); }
        finally
        {
            _checking = false;
            if (IsLoaded)
            {
                UpdateControls();
                if (SettingsHost.IsVisible && _category == 1) _preferences.Content = Ui.Scroll(AgentPreferences());
            }
        }
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    void SetupAgent(AgentView v)
    {
        if (v.Exe != null)
        {
            var psi = new ProcessStartInfo(v.Exe) { UseShellExecute = true };
            foreach (var a in CliLocator.LoginArgs(v.Kind)) psi.ArgumentList.Add(a);
            Process.Start(psi);
            v.Status.Text = "Đăng nhập xong thì bấm Kiểm tra lại";
            return;
        }
        var id = v.Kind switch { AgentKind.Claude => "Anthropic.ClaudeCode", AgentKind.Codex => "OpenAI.Codex", _ => "Google.AntigravityCLI" };
        if (!Confirm($"Cài {CliLocator.Name(v.Kind)} CLI bằng lệnh sau?\n\nwinget install --id {id} -e")) return;
        Process.Start(new ProcessStartInfo("cmd.exe", $"/k winget install --id {id} -e") { UseShellExecute = true });
        v.Status.Text = "Cài xong thì bấm Kiểm tra lại";
    }

    void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        var mode = (TeamMode)ModeBox.SelectedIndex;
        ModeHint.Text = mode switch
        {
            TeamMode.Company => "",
            TeamMode.AskAll => "Mỗi AI đọc project và trả lời riêng để bạn so sánh.",
            _ => "Một AI tự làm, không có review. Rẻ nhất cho việc nhỏ."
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
        _s.Project = Current;
        _s.Disabled = _agents.Values.Where(v => v.Enabled.IsChecked != true).Select(v => v.Kind).ToList();
        var oldModels = _s.Models;
        _s.Models = _agents.Values.Where(v => v.Model.Text.Trim() != "").ToDictionary(v => v.Kind, v => v.Model.Text.Trim());
        _s.Mode = ModeBox.SelectedIndex;
        _s.Worker = Worker;
        _s.Rounds = RoundsBox.SelectedIndex;
        _s.Parallel = ParallelBox.SelectedIndex + 1;
        _s.ApprovePlan = ApproveBox.IsChecked == true;
        if (oldModels.Count != _s.Models.Count || oldModels.Any(x => _s.Models.GetValueOrDefault(x.Key) != x.Value))
            RenderLeaves();
        PersistSettings();
    }
}

/// <summary>Tên thư mục cuối của một đường dẫn.</summary>
public sealed class LeafConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is string p ? Path.GetFileName(p) is { Length: > 0 } leaf ? leaf : p : "";
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
