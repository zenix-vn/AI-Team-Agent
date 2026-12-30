using System.Windows;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AiTeam.Core;

namespace AiTeam.Views;

public partial class DesignView : UserControl
{
    readonly SemaphoreSlim _decoders = new(3);
    int kind, version;
    string ratio = "1:1";
    public Design Request => new((DesignKind)kind, Brief.Text.Trim(), ratio, ArtStyle.Text, Folder.Text);
    record Item(string Root, string File, string Source);

    public DesignView()
    {
        InitializeComponent();
        void Options(Panel panel, string[] labels, Action<int> select, Func<int, FrameworkElement> symbol)
        {
            foreach (var (label, i) in labels.Select((s,i) => (s,i)))
            {
                var content = Ui.Stack(4, symbol(i), Ui.Text(label, 12, true,wrap:false));
                content.HorizontalAlignment = HorizontalAlignment.Center;
                var button = Ui.ClickCard(content, label, () =>
                {
                    foreach (Button b in panel.Children) b.Tag = null;
                    ((Button)panel.Children[i]).Tag = "on";
                    select(i);
                }, i == 0, 4);
                button.Margin = new(0,0,4,0);
                panel.Children.Add(button);
            }
            select(0);
        }
        Options(Types, ["Ảnh","Logo SVG","Mẫu HTML"], i =>
        {
            kind = i;
            PromptHint.Text = new[] { "Ví dụ: Góc làm việc bên cửa sổ, nắng sớm và nhiều cây xanh",
                "Ví dụ: Biểu tượng chú cáo cách điệu cho ứng dụng đọc sách", "Ví dụ: Trang đặt phòng có lịch và bộ lọc giá" }[i];
        }, i =>
        {
            var mark = Ui.Glyph(new[] { "\uEB9F", "\uE790", "\uE774" }[i], 20, "AccentBrush");
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            return mark;
        });
        Brief.TextChanged += (_, _) => PromptHint.Visibility = Brief.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        string[] ratios = ["1:1","16:9","9:16","4:3"];
        Options(Ratios, ratios, i => ratio = ratios[i], i =>
        {
            var rect = new Border { Width = new[]{16,24,9,20}[i], Height = new[]{16,13.5,16,15}[i],
                BorderThickness = new(1.5), CornerRadius = new(2), HorizontalAlignment = HorizontalAlignment.Center };
            rect.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            return new Grid { Height = 16, Children = { rect } };
        });
        foreach (var style in new[]{"Tối giản","Hoạt hình","Màu nước","3D","Ảnh chụp"})
        {
            var chip = Ui.Button(style, () => ArtStyle.Text = style);
            chip.Padding = new(8,4,8,4);
            chip.Margin = new(0,0,4,4);
            chip.FontSize = 13;
            Suggestions.Children.Add(chip);
        }
        IsVisibleChanged += (_, _) => { if (!IsVisible) version++; };
    }

    static bool SameContents(string a,string b)
    {
        using var left = File.OpenRead(a);
        using var right = File.OpenRead(b);
        if (left.Length != right.Length) return false;
        var buffer = new byte[65536];
        var other = new byte[65536];
        int n;
        while ((n = left.Read(buffer)) > 0)
            if (right.ReadAtLeast(other.AsSpan(0,n),n,false) != n || !buffer.AsSpan(0,n).SequenceEqual(other.AsSpan(0,n))) return false;
        return true;
    }

    public async void Refresh(string project, Workspace? pending)
    {
        PendingBar.Visibility = pending == null ? Visibility.Collapsed : Visibility.Visible;
        int id = ++version;
        if (!IsVisible) return;
        var request = Request;
        Library.Content = Ui.Muted("Đang tải thư viện…");
        try
        {
            await Task.Delay(160);
            if (id != version) return;
            var items = await Task.Run(() =>
            {
                if (!Path.IsPathFullyQualified(project)) throw new IOException("Hãy chọn dự án ở phía trên.");
                IEnumerable<Item> Read(string root, string source) => request.Files(root)
                    .OrderByDescending(File.GetLastWriteTimeUtc).Select(p => new Item(root,p,source));
                var saved = Read(project,"Trong dự án").ToList();
                if (pending == null) return saved;
                var drafts = Read(pending.WorkDir,"Bản nháp").Where(x =>
                {
                    var original = Path.Combine(project,Path.GetRelativePath(pending.WorkDir,x.File));
                    return !File.Exists(original) || !SameContents(original,x.File);
                });
                return drafts.Concat(saved).ToList();
            });
            if (id != version) return;
            if (items.Count == 0)
            {
                Library.Content = Ui.Card(Ui.Empty("icon_palette.png","Thư viện còn trống",
                    "Mô tả ý tưởng ở bên trái để tạo thiết kế đầu tiên.", Ui.Button("Viết mô tả", () => Brief.Focus())));
                return;
            }
            var gallery = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            gallery.Content = Ui.Tiles(216,12,items.Select(Tile));
            Library.Content = gallery;

            Button Tile(Item item)
            {
                var name = Path.GetFileName(item.File);
                var box = new Grid { Height = 148, ClipToBounds = true };
                box.SetResourceReference(Panel.BackgroundProperty,"RaisedBrush");
                var label = Ui.Text(name,14,true,wrap:true);
                label.MaxHeight = 44;
                var tile = Ui.ClickCard(Ui.Stack(8,box,label,
                    Ui.Badge(item.Source,item.Root == project ? "MutedBrush" : "AccentBrush")),name,() => Show(item),padding:12);
                tile.ToolTip = item.File;
                tile.Loaded += async (_, _) =>
                {
                    if (box.Children.Count == 0 && id == version) await Preview(item,box,360);
                };
                return tile;
            }

            async void Show(Item item)
            {
                var box = new Grid();
                var info = Ui.Muted("Đang tải…");
                void Open(bool folder)
                {
                    Task.Run(() =>
                    {
                        var path = request.Files(item.Root).First(p => p == item.File);
                        Process.Start(new ProcessStartInfo(folder ? Path.GetDirectoryName(path)! : path) { UseShellExecute = true });
                    }).ContinueWith(t =>
                    {
                        if (t.Exception != null && box.IsVisible) info.Text = t.Exception.GetBaseException().Message;
                    },TaskScheduler.FromCurrentSynchronizationContext());
                }
                Library.Content = Ui.Card(Ui.Rows(12,
                    (GridLength.Auto,Ui.Columns(8,(GridLength.Auto,Ui.IconButton("\uE72B","Quay lại",() => Library.Content = gallery)),
                        (new(1,GridUnitType.Star),Ui.Text(Path.GetFileName(item.File),16,true,wrap:true)))),
                    (new(1,GridUnitType.Star),box),(GridLength.Auto,info),
                    (GridLength.Auto,Ui.Row(8,Ui.Button("Mở file",()=>Open(false)),Ui.Button("Mở thư mục",()=>Open(true))))));
                try
                {
                    var size = await Task.Run(() => new FileInfo(item.File).Length);
                    if (id != version || !box.IsVisible) return;
                    info.Text = $"{item.Source}   ·   {size:N0} byte";
                    await Preview(item,box,1200,info);
                }
                catch (Exception e) { if (id == version) info.Text = e.Message; }
            }

            async Task Preview(Item item, Grid box, int limit, TextBlock? info = null)
            {
                var ext = Path.GetExtension(item.File).ToLowerInvariant();
                if (ext is ".html" or ".svg")
                {
                    var icon = Ui.Stack(8,Ui.Glyph(ext == ".html" ? "\uE943" : "\uE790",36,"AccentBrush"),Ui.Heading(ext[1..].ToUpperInvariant()));
                    icon.HorizontalAlignment = HorizontalAlignment.Center;
                    icon.VerticalAlignment = VerticalAlignment.Center;
                    box.Children.Add(icon);
                    return;
                }
                try
                {
                    await _decoders.WaitAsync();
                    (BitmapImage Image, string Size) result;
                    try
                    {
                        if (id != version) return;
                        result = await Task.Run(() => ReadImage(item.File,limit));
                    }
                    finally { _decoders.Release(); }
                    if (id != version) return;
                    box.Children.Add(new Image { Source = result.Image, Stretch = System.Windows.Media.Stretch.Uniform });
                    if (info != null) info.Text += "   ·   " + result.Size;
                }
                catch (Exception ex) { if (id == version) box.Children.Add(Ui.Muted("Không xem được ảnh. " + ex.Message)); }
            }
        }
        catch (Exception e)
        {
            if (id == version) Library.Content = Ui.Scroll(Ui.Empty("icon_no.png","Không mở được thư viện",e.Message,Ui.Button("Thử lại",()=>Refresh(project,pending))));
        }
    }

    public static BitmapImage Decode(string file) => ReadImage(file,1200).Image;
    static (BitmapImage Image,string Size) ReadImage(string file,int limit)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 64000000) throw new IOException("Ảnh quá lớn để xem trước.");
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if ((long)width * height > 64000000 || width <= 0 || height <= 0)
            throw new IOException("Kích thước ảnh không hợp lệ hoặc quá lớn.");
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width >= height) image.DecodePixelWidth = Math.Min(width, limit);
        else image.DecodePixelHeight = Math.Min(height, limit);
        image.EndInit();
        image.Freeze();
        return (image, $"{width} × {height} px");
    }
}
