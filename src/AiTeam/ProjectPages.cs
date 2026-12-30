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

    void RenderPage()
    {
        if (Pages == null) return;
        var view = Pages.Children.OfType<UserControl>().FirstOrDefault(v => v.IsVisible);
        if (view is not (OverviewView or ProjectsView or GitView or HistoryView)) return;
        var panel = new StackPanel { Margin = new(0, 0, 14, 10) };
        view.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var title = new TextBlock { Text = view switch { ProjectsView => "Dự án", HistoryView => "Lịch sử", GitView => "Git", _ => "Tổng quan" } };
        title.SetResourceReference(StyleProperty, "PageTitle");
        var reload = ActionButton("Tải lại", RenderPage);
        reload.Margin = new(0, 0, 0, 12);
        DockPanel.SetDock(reload, Dock.Right);
        panel.Children.Add(new DockPanel { Children = { reload, title } });
        if (!_restored || _busy)
        {
            panel.Children.Add(Note(_busy ? "Đang xử lý…" : "Đang khôi phục dự án…"));
            return;
        }
        try
        {
            switch (view)
            {
                case ProjectsView: Projects(panel); break;
                case HistoryView: HistoryPage(panel); break;
                case OverviewView: Overview(panel); break;
                case GitView when Current == "": panel.Children.Add(Note("Hãy chọn dự án.")); break;
                case GitView: LoadGit(panel, Current); break;
            }
        }
        catch (Exception ex) { panel.Children.Add(Note("Không tải được dữ liệu. " + ex.Message)); }
    }

    void Projects(StackPanel panel)
    {
        var tools = new StackPanel();
        var query = Field(panel,"Tìm theo tên, đường dẫn hoặc mô tả",_search);
        panel.Children.Add(Row(ActionButton("Thêm thư mục", () => Browse_Click(this,new())),
            ActionButton("Tạo dự án", () => Editor(tools,null,false)),
            ActionButton("Clone từ URL", () => Editor(tools,null,true))));
        panel.Children.Add(tools);
        var cards = new StackPanel { Margin = new(0,12,0,0) };
        panel.Children.Add(cards);
        var items = _projects.Load().OrderByDescending(p => p.Pinned).ThenByDescending(p => p.LastOpened);
        void Filter()
        {
            _search = query.Text;
            cards.Children.Clear();
            foreach (var p in items.Where(p => $"{p.Name} {p.Path} {p.Description}".Contains(_search,StringComparison.OrdinalIgnoreCase)))
            {
                var card = Card(cards, (p.Pinned ? "★  " : "") + p.Name);
                card.Children.Add(Detail(p.Description == "" ? p.Path : p.Path + "\n" + p.Description));
                card.Children.Add(Row(ActionButton(Current == p.Path ? "Đang mở" : "Chọn", () => SelectProject(p.Path)),
                    ActionButton(p.Pinned ? "Bỏ ghim" : "Ghim", () => { _projects.Update(p with { Pinned = !p.Pinned }); RenderPage(); }),
                    ActionButton("Sửa", () => { Editor(tools,p,false); tools.BringIntoView(); }),
                    ActionButton("Mở thư mục", () => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { p.Path } })),
                    ActionButton("Gỡ khỏi danh sách", () =>
                    {
                        if (!Idle || !Confirm($"Gỡ {p.Name} khỏi danh sách? Không xoá file trong {p.Path}.")) return;
                        _projects.Remove(p.Id);
                        SelectProject(Current == p.Path ? "" : Current);
                        RenderPage();
                    }, "DangerButton")));
            }
            if (cards.Children.Count == 0) cards.Children.Add(Note("Không có dự án phù hợp."));
        }
        query.TextChanged += (_,_) => Filter();
        Filter();
    }

    void Editor(StackPanel tools, ProjectInfo? item, bool clone)
    {
        tools.Children.Clear();
        var form = Card(tools,item != null ? "Sửa dự án" : clone ? "Clone" : "Dự án mới");
        var url = clone ? Field(form,"URL Git") : null;
        var path = item == null ? Field(form,"Đường dẫn đầy đủ tới thư mục trống hoặc mới") : null;
        var name = Field(form,"Tên dự án",item?.Name ?? "");
        var description = Field(form,"Mô tả",item?.Description ?? "");
        form.Children.Add(Row(ActionButton("Lưu", () =>
        {
            if (item != null)
            {
                _projects.Update(item with { Name = name.Text.Trim(), Description = description.Text });
                RenderPage();
                return;
            }
            var target = path!.Text.Trim();
            if (!Path.IsPathFullyQualified(target)) throw new ArgumentException("Cần đường dẫn đầy đủ.");
            var source = url?.Text.Trim();
            var label = name.Text.Trim() == "" ? null : name.Text.Trim();
            var details = description.Text;
            ChangeAsync(async () =>
            {
                var created = await Task.Run(() => source == null ? _projects.CreateAsync(target,label,details)
                    : _projects.CloneAsync(source,target,label,details));
                _busy = false;
                SelectProject(created.Path);
            });
        }, "PrimaryButton"), ActionButton("Huỷ", tools.Children.Clear)));
    }

    async void Overview(StackPanel host)
    {
        var panel = new System.Windows.Controls.Primitives.UniformGrid { Columns = 1 };
        host.Children.Add(panel);
        host.SizeChanged += (_, _) =>
        {
            var columns = host.ActualWidth >= 960 ? 2 : 1;
            if (panel.Columns != columns) panel.Columns = columns;
        };
        var path = Current;
        var active = Card(panel, path == "" ? "Chưa mở dự án" : Path.GetFileName(path));
        if (path != "") active.Children.Add(Detail(path));
        var status = Note(path == "" ? "Chọn dự án để xem Git." : "Đang đọc Git…");
        active.Children.Add(status);
        active.Children.Add(Detail(string.Join("\n",_agents.Values.Select(a => a.Side.ToolTip))));
        var pending = Card(panel,"Chờ gộp");
        if (_waiting.Count == 0) pending.Children.Add(Note("Không có bản chờ."));
        foreach (var item in _waiting)
            pending.Children.Add(Row(ActionButton("Xem thay đổi", () =>
            {
                if (Current != item.Workspace.ProjectDir && !SamePath(Current == "" ? "." : Current, item.Workspace.ProjectDir)) SelectProject(item.Workspace.ProjectDir);
                if (_pending?.WorktreeRoot != item.Workspace.WorktreeRoot && Idle) OpenPendingAsync(item);
                WorkNav.IsChecked = true;
                Tabs.SelectedItem = DiffTab;
            }), Detail(Path.GetFileName(item.Workspace.ProjectDir) + "   ·   " + FirstLine(item.Request))));
        try
        {
            var recent = Card(panel,"Mở gần đây");
            foreach (var p in _projects.Load().OrderByDescending(p => p.LastOpened).Take(5))
                recent.Children.Add(Row(ActionButton(p.Name, () => SelectProject(p.Path)),Detail(p.Path)));
            if (recent.Children.Count == 1) recent.Children.Add(Note("Chưa có dự án."));
            var latest = Card(panel, "Lượt chạy gần nhất");
            var runs = await Task.Run(_history.Read);
            var mine = runs.Where(r => r.Run != null && (path == "" || SamePath(r.Run.Project, path))).Take(4).ToList();
            foreach (var r in mine) latest.Children.Add(Row(ResultLabel(r.Run!), Detail($"{r.Run!.Started.LocalDateTime:dd/MM/yyyy HH:mm}   ·   {FirstLine(r.Run.Request)}")));
            if (mine.Count == 0) latest.Children.Add(Note("Chưa có lượt chạy."));
            if (path != "") status.Text = BranchLabel(await Task.Run(() => new GitService(path).StatusAsync()));
        }
        catch (Exception e) { status.Text = "Không tải được dữ liệu. " + e.Message; }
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

    async void HistoryPage(StackPanel panel)
    {
        var tools = new DockPanel { Margin = new(0, 0, 0, 12) };
        panel.Children.Add(tools);
        var cards = new StackPanel();
        panel.Children.Add(cards);
        cards.Children.Add(Note("Đang đọc lịch sử…"));
        List<HistoryEntry> all;
        try { all = await Task.Run(_history.Read); }
        catch (Exception e) { cards.Children.Clear(); cards.Children.Add(Note("Không đọc được lịch sử. " + e.Message)); return; }

        var filter = new ComboBox { Width = 230, Margin = new(12, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(filter, "Lọc theo dự án");
        filter.Items.Add("Tất cả dự án");
        foreach (var path in all.Select(r => r.Run?.Project).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)) filter.Items.Add(path);
        filter.SelectedIndex = Math.Max(0, filter.Items.IndexOf(_filter));
        var query = new TextBox { Text = _find };
        System.Windows.Automation.AutomationProperties.SetName(query, "Tìm trong lịch sử");
        var hint = Note("Tìm");
        hint.Margin = new(0, 0, 10, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(filter, Dock.Right);
        foreach (var c in new UIElement[] { filter, hint, query }) tools.Children.Add(c);

        void Filter()
        {
            _find = query.Text;
            _filter = filter.SelectedIndex > 0 ? filter.SelectedItem as string : null;
            cards.Children.Clear();
            var found = all.Where(r => (_filter == null || string.Equals(r.Run?.Project, _filter, StringComparison.OrdinalIgnoreCase))
                && $"{r} {r.Run?.Summary}".Contains(_find.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var r in found.Take(60)) RunCard(cards, r);
            if (found.Count == 0) cards.Children.Add(Note(all.Count == 0 ? "Chưa có lượt chạy nào." : "Không có lượt chạy phù hợp."));
            if (found.Count > 60) cards.Children.Add(Detail($"Còn {found.Count - 60} lượt cũ hơn. Tìm hoặc lọc để thấy."));
        }
        query.TextChanged += (_, _) => Filter();
        filter.SelectionChanged += (_, _) => Filter();
        Filter();
    }

    void RunCard(Panel parent, HistoryEntry entry)
    {
        var body = new StackPanel();
        var border = new Border { Child = body, Margin = new(0, 0, 0, 10) };
        border.SetResourceReference(StyleProperty, "Card");
        parent.Children.Add(border);
        if (entry.Run is { } r)
        {
            body.Children.Add(Row(ResultLabel(r), Detail($"{Path.GetFileName(r.Project)}   ·   {r.Started.LocalDateTime:dd/MM/yyyy HH:mm}   ·   {r.Duration:h\\:mm\\:ss}" +
                (r.EstimatedUsd is { } usd ? "   ·   " + Price(usd) : ""))));
            var request = Note(r.Request);
            request.MaxHeight = 60;
            request.TextTrimming = TextTrimming.CharacterEllipsis;
            request.ToolTip = r.Request;
            body.Children.Add(request);
        }
        else body.Children.Add(Note("Nhật ký cũ   ·   " + Path.GetFileNameWithoutExtension(entry.LogPath)));

        var box = new RichTextBox { IsReadOnly = true, IsDocumentEnabled = true, MaxHeight = 420, BorderThickness = new(0), Background = System.Windows.Media.Brushes.Transparent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        box.SetResourceReference(ForegroundProperty, "TextBrush");
        var view = new Expander { Header = "Xem nhật ký", Content = box };
        view.Expanded += async (_, _) =>
        {
            try
            {
                var text = await File.ReadAllTextAsync(entry.LogPath);
                var section = new System.Windows.Documents.Section();
                AddMarkdown(section, text);
                box.Document = new System.Windows.Documents.FlowDocument(section);
            }
            catch (Exception e) { box.Document = new System.Windows.Documents.FlowDocument(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(e.Message))); }
        };
        if (entry.Run is { } run)
            body.Children.Add(Row(ActionButton("Dùng lại yêu cầu", () =>
            {
                SelectProject(run.Project);
                WorkNav.IsChecked = true;
                PromptBox.Text = run.Request;
                PromptBox.Focus();
            })));
        body.Children.Add(view);
    }
}
