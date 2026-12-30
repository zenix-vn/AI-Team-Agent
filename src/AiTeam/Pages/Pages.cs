using AiTeam.Core;
using AiTeam.Views;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AiTeam;

public partial class MainWindow
{
    readonly ProjectStore _projects = new(Path.Combine(Settings.Dir, "projects.json"));
    /// <summary>Các bản chờ gộp trên đĩa, kể cả bản đang mở.</summary>
    readonly List<WorkspaceMetadata> _waiting = [];
    bool _busy, _restored, _binding;
    string _search = "", _find = "";
    string? _filter;
    string Current = "";

    static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    void Report(Exception error) => MessageBox.Show(this, "Không thể hoàn tất thao tác. " + error.Message, "AI Team");
    void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) { Report(error); }
    }

    void InitializeProjects()
    {
        foreach (UserControl view in Pages.Children)
            if (view is OverviewView or ProjectsView or GitView or HistoryView)
                view.IsVisibleChanged += (_, _) => { if (view.IsVisible) RenderPage(); };
    }

    async Task RestoreAsync()
    {
        try
        {
            _waiting.AddRange(await Task.Run(() => Workspace.DiscoverAsync(Storage)));
            await Task.Run(() =>
            {
                var firstRun = !File.Exists(Path.Combine(Settings.Dir, "projects.json"));
                var paths = _s.KnownProjects(firstRun);
                if (firstRun) paths = paths.Append(_s.Project);
                _projects.Import(paths.Where(Directory.Exists));
            });
            _restored = true;
            SelectProject(Directory.Exists(_s.Project) && _projects.Load().Any(p => SamePath(p.Path, _s.Project)) ? _s.Project : "");
        }
        catch (Exception e) { Report(e); }
        finally
        {
            UpdateControls();
            RenderPage();
        }
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Chọn thư mục dự án" };
        if (d.ShowDialog(this) == true) Guard(() => SelectProject(d.FolderName));
    }

    void ProjectChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_binding && ProjectBox.SelectedItem is string path)
        {
            try { SelectProject(path); }
            catch (Exception ex)
            {
                _binding = true;
                ProjectBox.SelectedItem = Current;
                _binding = false;
                Report(ex);
            }
        }
    }

    void SelectProject(string path)
    {
        if (!Idle) throw new InvalidOperationException("Hãy chờ thao tác hoàn tất.");
        if (path.Length > 0)
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Directory.Exists(path)) throw new IOException("Không tìm thấy thư mục " + path);
            var item = _projects.Load().FirstOrDefault(p => SamePath(p.Path, path));
            if (item == null) _projects.Add(path);
            else _projects.Update(item with { LastOpened = DateTimeOffset.Now });
        }
        _binding = true;
        try
        {
            ProjectBox.ItemsSource = _projects.Load().Select(p => p.Path).ToList();
            ProjectBox.SelectedItem = ProjectBox.Items.Cast<string>().FirstOrDefault(p => path != "" && SamePath(path,p));
            if (Current != path)
            {
                Current = _s.Project = path;
                _logFile = null;
                TeamLog.Document.Blocks.Clear();
                TeamEmpty.Visibility = Visibility.Visible;
                ProgressCard.Visibility = Visibility.Collapsed;
                Tabs.SelectedIndex = 0;
                foreach (var a in _agents.Values) a.Live.Clear();
                PromptBox.Clear();
                StatusText.Text = path == "" ? "Hãy chọn dự án ở phía trên." : "Sẵn sàng nhận việc.";
                ShowBoard(path == "" ? null : _boards.Load(path));
                HidePending();
                if (path != "" && _waiting.LastOrDefault(w => SamePath(w.Workspace.ProjectDir, path)) is { } waiting) OpenPendingAsync(waiting);
            }
            if (Studio.IsVisible) RefreshDesign();
            RenderPage();
            _s.Save();
        }
        finally { _binding = false; }
    }

    /// <summary>Mở lại một bản chờ và giữ khoá để cửa sổ app khác không dùng cùng lúc.</summary>
    async void OpenPendingAsync(WorkspaceMetadata item)
    {
        SetWorking(true);
        try
        {
            HidePending();
            var data = await Task.Run(() => Workspace.OpenAsync(Storage, item.Workspace.WorktreeRoot + ".json"));
            if (data == null) { StatusText.Text = "Có bản chờ gộp của dự án này nhưng đang được một cửa sổ khác mở, hoặc không còn hợp lệ."; return; }
            await ShowPendingAsync(data.Workspace, keepEmpty: true);
            AddStage("Bản chờ gộp từ lần trước", data.Request);
            StatusText.Text = "Đã mở lại bản chờ. Bạn có thể xem, gộp, bỏ hoặc nhắn tiếp.";
        }
        catch (Exception ex) { Report(ex); }
        finally { SetWorking(false); }
    }

    static TextBlock Note(string value, int size = 14) => new()
    {
        Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
        FontWeight = size > 14 ? FontWeights.SemiBold : FontWeights.Normal, Margin = new(0,4,0,6)
    };

    static TextBlock Detail(string text)
    {
        var label = Note(text);
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return label;
    }

    static WrapPanel Row(params UIElement[] children)
    {
        var row = new WrapPanel();
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    static StackPanel Card(Panel parent, string heading)
    {
        var body = new StackPanel();
        body.Children.Add(Note(heading,17));
        var border = new Border { Child = body, BorderThickness = new(1), Margin = new(0,0,12,12) };
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.PaddingProperty, "CardPadding");
        border.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
        parent.Children.Add(border);
        return body;
    }

    static TextBox Field(Panel panel, string label, string value = "")
    {
        panel.Children.Add(Note(label));
        var box = new TextBox { Text = value, Margin = new(0,0,0,8) };
        System.Windows.Automation.AutomationProperties.SetName(box,label);
        panel.Children.Add(box);
        return box;
    }

    Button ActionButton(string title, Action action, string style = "SecondaryButton")
    {
        var button = new Button { Content = new TextBlock { Text = title }, Margin = new(0,4,8,4), Padding = new(12,6,12,6) };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        button.SetResourceReference(StyleProperty, style);
        button.Click += (_,_) => Guard(action);
        return button;
    }

    bool Confirm(string question) => MessageBox.Show(this, question, "Xác nhận", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    async void ChangeAsync(Func<Task> change)
    {
        if (!Idle) { Report(new InvalidOperationException("Hãy chờ nhóm hoặc thao tác hiện tại hoàn tất.")); return; }
        _busy = true;
        UpdateControls();
        RenderPage();
        try { await change(); }
        catch (Exception ex) { Report(ex); }
        finally
        {
            _busy = false;
            UpdateControls();
            RenderPage();
        }
    }

    /// <summary>Dựng lại trang đang mở. Trang Làm việc và Thiết kế tự cập nhật nên không qua đây.</summary>
    void RenderPage()
    {
        if (Pages == null || !IsInitialized) return;
        var view = Pages.Children.OfType<UserControl>().FirstOrDefault(v => v.IsVisible);
        if (view is not (OverviewView or ProjectsView or GitView or HistoryView)) return;
        if (!_restored || _busy)
        {
            view.Content = Ui.Empty("icon_hourglass.png", _busy ? "Đang xử lý…" : "Đang khôi phục dự án…", "");
            return;
        }
        try
        {
            view.Content = view switch
            {
                ProjectsView => ProjectsPage(), HistoryView => HistoryPage(), OverviewView => OverviewPage(),
                _ when Current == "" => Ui.Empty("icon_folder.png", "Chưa mở dự án", "Chọn một dự án ở phía trên để xem Git."),
                _ => GitPage(Current)
            };
        }
        catch (Exception ex) { view.Content = Ui.Empty("icon_no.png", "Không tải được dữ liệu", ex.Message, Ui.Button("Thử lại", RenderPage)); }
    }

    static string FirstLine(string text)
    {
        var line = text.TrimStart().Split('\n')[0].Trim();
        return line.Length > 110 ? line[..110] + "…" : line;
    }

    static TextBlock ResultLabel(RunHistory r)
    {
        var label = new TextBlock { Text = r.Result, FontWeight = FontWeights.SemiBold, Margin = new(0, 4, 12, 6) };
        label.SetResourceReference(TextBlock.ForegroundProperty, r.Result switch
        {
            "Đạt" or "Xong" => "ReadyBrush", "Lỗi" or "Thất bại" => "DangerBrush", _ => "WarningBrush"
        });
        return label;
    }
}
