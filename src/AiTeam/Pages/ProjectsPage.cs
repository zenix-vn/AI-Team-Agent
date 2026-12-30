using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AiTeam.Core;
using AiTeam.Office;
using AiTeam.Views;
using Microsoft.Win32;

namespace AiTeam;

public partial class MainWindow
{
    int _projectSort;
    int _projectsGen;

    static readonly string[] ProjectAvatarColors =
    [
        "#F2B880", "#8FD3C7", "#F4A7B9", "#A8C7F0",
        "#C7B6F2", "#A6D99B", "#F4D17A", "#F09D7E"
    ];

    FrameworkElement ProjectsPage()
    {
        var gen = ++_projectsGen;
        var subtitle = Ui.Muted("Đang tải…", 13.5);
        var addFolder = Ui.Button("Thêm thư mục", () => Browse_Click(this, new()), "SecondaryButton", "\uE8B7");
        var createBtn = Ui.Primary("Dự án mới", OpenNewProjectDialog, "\uE710");
        if (!Idle)
        {
            addFolder.IsEnabled = false;
            createBtn.IsEnabled = false;
            addFolder.ToolTip = createBtn.ToolTip = "Hãy chờ thao tác hiện tại hoàn tất.";
        }

        var actions = Ui.Row(8, addFolder, createBtn);
        var header = Ui.Split(Ui.Stack(0, Ui.Heading("Dự án", 26), subtitle), actions, 20);
        var bodyHost = new Grid();
        bodyHost.Children.Add(Ui.Empty("icon_hourglass.png", "Đang tải danh sách dự án…", ""));

        var root = Ui.Rows(16, (GridLength.Auto, header), (new(1, GridUnitType.Star), bodyHost));
        LoadProjectsAsync(root, subtitle, bodyHost, gen);
        return root;
    }

    async void LoadProjectsAsync(FrameworkElement root, TextBlock subtitle, Grid bodyHost, int gen)
    {
        IReadOnlyList<ProjectInfo> items;
        try
        {
            items = await Task.Run(() => _projects.Load());
        }
        catch (Exception ex)
        {
            if (!IsProjectsPageCurrent(root, gen)) return;
            subtitle.Text = "Không tải được danh sách";
            bodyHost.Children.Clear();
            bodyHost.Children.Add(Ui.Empty("icon_no.png", "Không đọc được danh sách dự án", ex.Message,
                Ui.Button("Thử lại", RenderPage, "SecondaryButton", "\uE72C")));
            return;
        }

        if (!IsProjectsPageCurrent(root, gen)) return;

        subtitle.Text = $"{items.Count} dự án";
        bodyHost.Children.Clear();

        if (items.Count == 0)
        {
            bodyHost.Children.Add(Ui.Empty(
                "icon_folder.png",
                "Chưa có dự án nào",
                "Tạo dự án mới hoặc thêm một thư mục có sẵn để nhóm AI bắt đầu làm việc.",
                Ui.Button("Thêm thư mục có sẵn", () => Browse_Click(this, new()), "SecondaryButton", "\uE8B7")));
            return;
        }

        var query = Ui.Input("Tìm theo tên, đường dẫn hoặc mô tả…", _search);
        query.MinWidth = 220;
        var sort = Ui.Choice(["Mở gần đây", "Tên (A–Z)"], _projectSort);
        sort.Width = 160;
        AutomationProperties.SetName(sort, "Sắp xếp dự án");

        var filterBar = Ui.Split(query, Ui.Row(8, Ui.Muted("Sắp xếp:", 13.5), sort), 12);
        filterBar.Margin = new(0, 0, 12, 0);
        var gridHost = new StackPanel();
        var scroller = Ui.Scroll(gridHost);
        bodyHost.Children.Add(Ui.Rows(16, (GridLength.Auto, filterBar), (new(1, GridUnitType.Star), scroller)));

        void ApplyFilter()
        {
            _search = query.Text;
            _projectSort = Math.Max(0, sort.SelectedIndex);
            var term = _search.Trim();

            var filtered = items.Where(p =>
                term.Length == 0 ||
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Path.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(term, StringComparison.OrdinalIgnoreCase));

            var ordered = _projectSort == 1
                ? filtered.OrderByDescending(p => p.Pinned).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                : filtered.OrderByDescending(p => p.Pinned).ThenByDescending(p => p.LastOpened);

            var list = ordered.ToList();
            gridHost.Children.Clear();

            if (list.Count == 0)
            {
                gridHost.Children.Add(Ui.Empty(
                    "icon_folder.png",
                    "Không tìm thấy dự án phù hợp",
                    "Thử từ khoá khác hoặc xoá bộ lọc tìm kiếm.",
                    Ui.Button("Xoá tìm kiếm", () => query.Text = "")));
                return;
            }

            gridHost.Children.Add(Ui.Tiles(330, 12, list.Select(BuildProjectCard)));
        }

        query.TextChanged += (_, _) => ApplyFilter();
        sort.SelectionChanged += (_, _) => ApplyFilter();
        ApplyFilter();
    }

    bool IsProjectsPageCurrent(FrameworkElement root, int gen) =>
        gen == _projectsGen &&
        Pages.Children.OfType<ProjectsView>().FirstOrDefault() is { IsVisible: true } v &&
        ReferenceEquals(v.Content, root);

    UIElement BuildProjectCard(ProjectInfo p)
    {
        var isCurrent = Current != "" && SamePath(Current, p.Path);
        var hasWaiting = _waiting.Any(w => SamePath(w.Workspace.ProjectDir, p.Path));

        var avatar = ProjectAvatar(p.Name);

        var titleText = Ui.Text(p.Name, 16, true, "TextBrush", wrap: false);
        titleText.ToolTip = p.Name;

        UIElement titleRow = p.Pinned
            ? Ui.Row(6, titleText, PinGlyph())
            : titleText;
        // Chừa khoảng phải cho nút ba chấm nằm chồng ở góc trên phải.
        var titleBox = new Grid { Margin = new(0, 0, 36, 0) };
        titleBox.Children.Add(titleRow);

        var descText = string.IsNullOrWhiteSpace(p.Description) ? "Chưa có mô tả" : p.Description.Trim();
        var desc = Ui.Text(descText, 13.5, false, string.IsNullOrWhiteSpace(p.Description) ? "MutedBrush" : "TextBrush", wrap: true);
        desc.MaxHeight = 40;
        desc.Opacity = string.IsNullOrWhiteSpace(p.Description) ? 0.8 : 0.92;
        if (!string.IsNullOrWhiteSpace(p.Description)) desc.ToolTip = p.Description.Trim();

        var pathBlock = Ui.Muted(ShortenPath(p.Path, 42), 12.5, wrap: false);
        pathBlock.ToolTip = p.Path;

        var top = Ui.Columns(12,
            (GridLength.Auto, avatar),
            (new(1, GridUnitType.Star), Ui.Stack(4, titleBox, pathBlock)));

        var badges = Ui.Row(6,
            isCurrent ? Ui.Badge("Đang mở", "ReadyBrush") : null,
            hasWaiting ? Ui.Badge("Chờ gộp", "WarningBrush") : null);

        var opened = Ui.Muted("Mở " + Ui.Ago(p.LastOpened), 12.5, wrap: false);
        opened.ToolTip = p.LastOpened.LocalDateTime.ToString("dd/MM/yyyy HH:mm");

        var footer = badges.Children.Count > 0
            ? (UIElement)Ui.Split(badges, opened, 8)
            : opened;

        var content = Ui.Rows(10,
            (GridLength.Auto, top),
            (new(1, GridUnitType.Star), desc),
            (GridLength.Auto, footer));

        var card = Ui.ClickCard(content, $"Mở dự án {p.Name}", () =>
        {
            if (!Idle && !isCurrent)
            {
                Report(new InvalidOperationException("Hãy chờ thao tác hiện tại hoàn tất."));
                return;
            }
            if (Idle) SelectProject(p.Path);
            WorkNav.IsChecked = true;
        }, selected: isCurrent, padding: 14);

        var menu = Ui.Menu($"Thao tác cho {p.Name}",
            (p.Pinned ? "Bỏ ghim" : "Ghim lên đầu", () => TogglePinProject(p)),
            ("Sửa tên và mô tả", () => OpenEditProjectDialog(p)),
            ("Mở thư mục", () => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { p.Path } })),
            ("Gỡ khỏi danh sách", () => RemoveProject(p)));
        menu.HorizontalAlignment = HorizontalAlignment.Right;
        menu.VerticalAlignment = VerticalAlignment.Top;
        menu.Margin = new(0, 8, 8, 0);
        Panel.SetZIndex(menu, 1);

        var wrapper = new Grid();
        wrapper.Children.Add(card);
        wrapper.Children.Add(menu);
        return wrapper;
    }

    static TextBlock PinGlyph()
    {
        var g = Ui.Glyph("\uE718", 13, "AccentBrush");
        g.ToolTip = "Đã ghim";
        return g;
    }

    static Border ProjectAvatar(string name)
    {
        var initial = "?";
        foreach (var ch in name.Trim())
        {
            if (char.IsLetterOrDigit(ch)) { initial = char.ToUpperInvariant(ch).ToString(); break; }
        }
        var hash = 0;
        foreach (var ch in name.ToLowerInvariant()) hash = (hash * 31) + ch;
        var color = ProjectAvatarColors[Math.Abs(hash) % ProjectAvatarColors.Length];

        var letter = new TextBlock
        {
            Text = initial,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Art.Frozen("#3B2A4A")
        };
        letter.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFont");

        var box = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new(12),
            BorderThickness = new(2),
            Background = Art.Frozen(color),
            VerticalAlignment = VerticalAlignment.Top,
            Child = letter
        };
        box.SetResourceReference(Border.BorderBrushProperty, "InkBrush");
        return box;
    }

    static string ShortenPath(string fullPath, int maxLength)
    {
        if (string.IsNullOrEmpty(fullPath) || fullPath.Length <= maxLength) return fullPath;
        var root = Path.GetPathRoot(fullPath) ?? "";
        var trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        var parts = trimmed[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2) return fullPath;
        var tail = Path.Combine(parts[^2], parts[^1]);
        var compact = $"{root}…{Path.DirectorySeparatorChar}{tail}";
        return compact.Length < fullPath.Length ? compact : fullPath;
    }

    void TogglePinProject(ProjectInfo p)
    {
        _projects.Update(p with { Pinned = !p.Pinned });
        RenderPage();
    }

    void RemoveProject(ProjectInfo p)
    {
        if (!Idle)
        {
            Report(new InvalidOperationException("Hãy chờ thao tác hiện tại hoàn tất."));
            return;
        }
        if (!Confirm($"Gỡ \"{p.Name}\" khỏi danh sách?\n\nCác file trong {p.Path} vẫn được giữ nguyên.")) return;
        _projects.Remove(p.Id);
        SelectProject(Current != "" && SamePath(Current, p.Path) ? "" : Current);
        RenderPage();
    }

    void OpenEditProjectDialog(ProjectInfo p)
    {
        var nameBox = Ui.Input("Nhập tên dự án", p.Name);
        var descBox = Ui.Input("Mô tả ngắn về dự án (tuỳ chọn)", p.Description, multiline: true);

        var body = Ui.Stack(12,
            Ui.Field("Tên dự án", nameBox),
            Ui.Field("Mô tả", descBox));

        Ui.Dialog(this, "Sửa thông tin dự án", body, "Lưu thay đổi", () =>
        {
            var newName = nameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(newName)) return Task.FromResult<string?>("Tên dự án không được để trống.");
            if (newName.StartsWith('-') || newName.Contains('\0')) return Task.FromResult<string?>("Tên dự án không hợp lệ.");
            _projects.Update(p with { Name = newName, Description = descBox.Text.Trim() });
            RenderPage();
            return Task.FromResult<string?>(null);
        }, width: 480);
    }

    void OpenNewProjectDialog()
    {
        if (!Idle)
        {
            Report(new InvalidOperationException("Hãy chờ thao tác hiện tại hoàn tất."));
            return;
        }

        var defaultParent = DefaultParentFolder();
        var modeBlank = new RadioButton { Content = "Tạo dự án trống", IsChecked = true, GroupName = "NewProjectMode", VerticalAlignment = VerticalAlignment.Center };
        var modeClone = new RadioButton { Content = "Tải từ địa chỉ Git (clone)", GroupName = "NewProjectMode", VerticalAlignment = VerticalAlignment.Center };

        var urlBox = Ui.Input("https://github.com/ten/du-an.git");
        var urlField = Ui.Field("Địa chỉ Git", urlBox, "Dán đường dẫn kho Git (HTTPS hoặc SSH).");
        urlField.Visibility = Visibility.Collapsed;

        var nameBox = Ui.Input("Ví dụ: ung-dung-ban-hang");
        var parentBox = Ui.Input("Chọn thư mục chứa dự án", defaultParent);
        parentBox.IsReadOnly = true;

        var pickFolderBtn = Ui.Button("Chọn…", () =>
        {
            var dlg = new OpenFolderDialog { Title = "Chọn thư mục cha" };
            if (Directory.Exists(parentBox.Text)) dlg.InitialDirectory = parentBox.Text;
            if (dlg.ShowDialog(this) == true) parentBox.Text = dlg.FolderName;
        }, "SecondaryButton", "\uE8B7");

        var previewLabel = Ui.Muted("", 12.5, wrap: false);
        var descBox = Ui.Input("Mô tả ngắn về dự án (tuỳ chọn)", "", multiline: true);

        bool userEditedName = false;
        bool settingName = false;

        void UpdatePreview()
        {
            var parent = parentBox.Text.Trim();
            var name = nameBox.Text.Trim();
            if (parent == "" || name == "")
            {
                previewLabel.Text = "Chọn thư mục cha và nhập tên để xem đường dẫn cuối.";
                previewLabel.ToolTip = null;
                return;
            }
            var safeFolder = SanitizeFolderName(name);
            var combined = Path.Combine(parent, safeFolder);
            previewLabel.Text = "Thư mục sẽ tạo: " + ShortenPath(combined, 56);
            previewLabel.ToolTip = combined;
        }

        modeBlank.Checked += (_, _) => urlField.Visibility = Visibility.Collapsed;
        modeClone.Checked += (_, _) => urlField.Visibility = Visibility.Visible;

        nameBox.TextChanged += (_, _) =>
        {
            if (!settingName) userEditedName = nameBox.Text.Trim().Length > 0;
            UpdatePreview();
        };

        parentBox.TextChanged += (_, _) => UpdatePreview();

        urlBox.TextChanged += (_, _) =>
        {
            if (userEditedName) return;
            var suggested = SuggestNameFromGitUrl(urlBox.Text);
            if (suggested == "") return;
            settingName = true;
            nameBox.Text = suggested;
            settingName = false;
            UpdatePreview();
        };

        UpdatePreview();

        var parentRow = Ui.Split(parentBox, pickFolderBtn, 8);
        var body = Ui.Stack(12,
            Ui.Row(20, modeBlank, modeClone),
            urlField,
            Ui.Field("Tên dự án", nameBox),
            Ui.Field("Thư mục cha", parentRow),
            previewLabel,
            Ui.Field("Mô tả (tuỳ chọn)", descBox));

        Ui.Dialog(this, "Dự án mới", body, "Tạo dự án", async () =>
        {
            if (!Idle) return "Hãy chờ thao tác hiện tại hoàn tất.";

            var isClone = modeClone.IsChecked == true;
            var url = urlBox.Text.Trim();
            var name = nameBox.Text.Trim();
            var parent = parentBox.Text.Trim();
            var desc = descBox.Text.Trim();

            if (isClone && url == "") return "Hãy nhập địa chỉ Git để tải về.";
            if (name == "") return "Hãy nhập tên dự án.";
            if (name.StartsWith('-') || name.Contains('\0')) return "Tên dự án không hợp lệ.";
            if (parent == "" || !Directory.Exists(parent)) return "Hãy chọn một thư mục cha đang tồn tại.";

            var folderName = SanitizeFolderName(name);
            if (folderName == "") return "Tên dự án chứa ký tự không thể dùng làm tên thư mục.";
            var target = Path.Combine(parent, folderName);

            var created = await Task.Run(() => isClone
                ? _projects.CloneAsync(url, target, name, desc)
                : _projects.CreateAsync(target, name, desc));

            SelectProject(created.Path);
            WorkNav.IsChecked = true;
            return null;
        }, width: 540);
    }

    string DefaultParentFolder()
    {
        if (Current != "" && Path.GetDirectoryName(Current) is { } curParent && Directory.Exists(curParent))
            return curParent;
        try
        {
            var first = _projects.Load().OrderByDescending(p => p.LastOpened).FirstOrDefault();
            if (first != null && Path.GetDirectoryName(first.Path) is { } p && Directory.Exists(p))
                return p;
        }
        catch { }
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(docs) ? docs : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    static string SuggestNameFromGitUrl(string raw)
    {
        var s = raw.Trim().TrimEnd('/', '\\');
        if (s == "") return "";
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        var sep = s.LastIndexOfAny(['/', ':', '\\']);
        var leaf = sep >= 0 ? s[(sep + 1)..] : s;
        return SanitizeFolderName(leaf);
    }

    static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.');
        return cleaned;
    }
}
