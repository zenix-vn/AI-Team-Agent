using AiTeam.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AiTeam;

/// <summary>Hai ngăn trong hồ sơ để khách duyệt: ảnh thiết kế giao diện, và các tài liệu dự án kèm từng phiên bản.</summary>
public partial class MainWindow
{
    sealed record Screen(string File, string Name, DateTime Written);

    string _designKey = "", _docKey = "";
    string? _docTitle;

    /// <summary>Nơi công ty đang làm: bản sao riêng, hoặc thẳng trong project nếu project không có Git.</summary>
    string WorkFolder => _pending?.WorkDir ?? Current;

    static List<Screen> Screens(string root)
    {
        var dir = Path.Combine(root, "thiet-ke");
        if (root == "" || !Directory.Exists(dir)) return [];
        try
        {
            // Trang chính trước, bản điện thoại nằm ngay sau bản máy tính.
            return Directory.EnumerateFiles(dir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
                .Select(f => new Screen(f, ScreenName(f), File.GetLastWriteTimeUtc(f))).OrderBy(s => Path.GetFileName(s.File).Contains("trang-chu", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(s => Path.GetFileNameWithoutExtension(s.File), StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // Tên màn hình lấy từ tiêu đề của file ghi chú đi kèm, vì tên file không có dấu.
    static string ScreenName(string file)
    {
        const string phone = "-dien-thoai";
        var name = Path.GetFileNameWithoutExtension(file);
        var small = name.EndsWith(phone, StringComparison.OrdinalIgnoreCase);
        if (small) name = name[..^phone.Length];
        var title = name.Replace('-', ' ');
        try
        {
            var note = Path.Combine(Path.GetDirectoryName(file)!, name + ".md");
            if (File.Exists(note) && File.ReadLines(note).Take(10).FirstOrDefault(l => l.StartsWith("# ")) is { } head) title = head[2..].Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (title == "" ? name : char.ToUpper(title[0]) + title[1..]) + (small ? " (điện thoại)" : "");
    }

    /// <summary>Có ảnh thiết kế hay không. Trong lúc nhóm đang vẽ thì ảnh hiện dần.</summary>
    async void RenderDesigns(CompanyBoard? b)
    {
        var root = WorkFolder;
        var list = b == null ? [] : await Task.Run(() => Screens(root));
        if (root != WorkFolder) return;
        var key = string.Join("|", list.Select(s => s.File + s.Written.Ticks));
        if (key == _designKey && (key != "" || !Office.DesignTab.IsVisible)) return;
        _designKey = key;
        Office.DesignTab.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (list.Count == 0) { if (Office.DesignTab.IsSelected) Office.Side.SelectedIndex = 0; Office.DesignHost.Content = null; return; }
        var tiles = new List<UIElement>();
        foreach (var (s, i) in list.Select((s, i) => (s, i)))
        {
            var picture = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, MaxHeight = 420 };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            tiles.Add(Ui.ClickCard(Ui.Stack(8, Ui.Text(s.Name, 14.5, true), picture), "Xem lớn: " + s.Name, () => OpenViewer(list, i), padding: 10));
            Fill(picture, s.File);
        }
        Office.DesignHost.Content = Ui.Stack(10, Ui.Muted($"{list.Count} ảnh thiết kế. Bấm vào ảnh để xem lớn."), Ui.Tiles(300, 10, tiles));

        static async void Fill(Image picture, string file) => picture.Source = await Task.Run(() => LoadImage(file));
    }

    /// <summary>Xem lớn: vừa bề ngang cửa sổ, cuộn dọc, phím mũi tên trái phải để chuyển màn hình.</summary>
    void OpenViewer(IReadOnlyList<Screen> list, int at)
    {
        var area = SystemParameters.WorkArea;
        var w = new Window { Owner = this, Width = area.Width * 0.82, Height = area.Height * 0.9, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = FontFamily, FontSize = FontSize };
        w.SetResourceReference(BackgroundProperty, "BackgroundBrush");
        w.SetResourceReference(ForegroundProperty, "TextBrush");
        var picture = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        var scroll = new ScrollViewer { Content = picture, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var title = Ui.Heading("");
        var count = Ui.Muted("");
        async void Go(int step)
        {
            at = (at + step + list.Count) % list.Count;
            var s = list[at];
            (w.Title, title.Text, count.Text) = (s.Name, s.Name, $"{at + 1}/{list.Count}");
            var image = await Task.Run(() => LoadImage(s.File));
            if (s == list[at]) { picture.Source = image; scroll.ScrollToHome(); }
        }
        var bar = Ui.Split(title, Ui.Row(8, count, Ui.IconButton("\uE76B", "Màn hình trước", () => Go(-1)), Ui.IconButton("\uE76C", "Màn hình sau", () => Go(1)), Ui.Button("Đóng", w.Close)));
        w.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Escape) w.Close(); else Go(e.Key == Key.Left ? -1 : 1);
        };
        w.Content = new Border { Padding = new(18, 12, 18, 16), Child = Ui.Rows(10, (GridLength.Auto, bar), (new(1, GridUnitType.Star), scroll)) };
        Go(0);
        w.Show();
    }

    /// <summary>Tài liệu dự án: chọn tài liệu bên trên, mỗi phiên bản ghi rõ đã bổ sung gì.</summary>
    void RenderDocs(CompanyBoard? b)
    {
        var docs = b?.Docs ?? [];
        var key = b == null ? "" : b.Started.Ticks + ":" + docs.Count;
        if (key == _docKey) return;
        _docKey = key;
        Office.DocsTab.Visibility = docs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (docs.Count == 0) { if (Office.DocsTab.IsSelected) Office.Side.SelectedIndex = 0; Office.DocsHost.Content = null; return; }

        var titles = docs.Select(d => d.Title).Distinct().ToList();
        var box = new RichTextBox { IsReadOnly = true, IsDocumentEnabled = true, BorderThickness = new(0), Background = Brushes.Transparent, FontFamily = FontFamily, FontSize = 14, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        box.SetResourceReference(ForegroundProperty, "TextBrush");
        System.Windows.Automation.AutomationProperties.SetName(box, "Nội dung tài liệu");
        var versions = new ComboBox();
        System.Windows.Automation.AutomationProperties.SetName(versions, "Phiên bản");
        List<ProjectDoc> mine = [];
        void Read()
        {
            if (versions.SelectedIndex < 0) return;
            var d = mine[versions.SelectedIndex];
            Write(box, (d.Change == "" ? "" : $"## Đã bổ sung ở bản {d.Version}\n{d.Change}\n\n") + d.Text);
        }
        void Pick(string title)
        {
            _docTitle = title;
            mine = docs.Where(d => d.Title == title).Reverse().ToList();
            versions.ItemsSource = mine.Select(d => $"Bản {d.Version}, {d.At.LocalDateTime:HH:mm dd/MM}, {d.By}").ToList();
            versions.SelectedIndex = 0;
        }
        versions.SelectionChanged += (_, _) => Read();
        var choice = Ui.Choice(titles, -1, i => Pick(titles[i]));
        System.Windows.Automation.AutomationProperties.SetName(choice, "Tài liệu");
        choice.SelectedIndex = Math.Max(0, titles.IndexOf(_docTitle ?? ""));
        Office.DocsHost.Content = Ui.Rows(8, (GridLength.Auto, choice), (GridLength.Auto, versions), (new(1, GridUnitType.Star), box));
    }

    /// <summary>Mở thứ khách cần xem: trang web thì mở bằng trình duyệt, còn lại mở thư mục.</summary>
    void OpenProduct(bool design)
    {
        var root = WorkFolder;
        var target = design && Directory.Exists(Path.Combine(root, "thiet-ke")) ? Path.Combine(root, "thiet-ke")
            : File.Exists(Path.Combine(root, "index.html")) ? Path.Combine(root, "index.html") : root;
        if (target != "") System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
    }
}
