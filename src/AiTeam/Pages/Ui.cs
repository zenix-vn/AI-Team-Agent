using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AiTeam.Office;

namespace AiTeam;

/// <summary>Bộ thành phần dùng chung cho mọi trang. Trang nào cũng dựng từ đây để cùng một kiểu chữ, khoảng cách và màu.</summary>
static class Ui
{
    /// <summary>Cửa sổ chính gán vào để lỗi trong nút bấm hiện ra cho người dùng thay vì làm sập app.</summary>
    public static Action<Exception> OnError = _ => { };

    // ---- Chữ ----

    public static TextBlock Text(string text, double size = 14.5, bool bold = false, string brush = "TextBrush", bool wrap = true)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (!wrap) t.ToolTip = text;
        return t;
    }

    public static TextBlock Muted(string text, double size = 13, bool wrap = true) => Text(text, size, false, "MutedBrush", wrap);

    /// <summary>Tiêu đề trong thẻ hoặc nhóm.</summary>
    public static TextBlock Heading(string text, double size = 18)
    {
        var t = Text(text, size, true);
        t.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFont");
        return t;
    }

    /// <summary>Biểu tượng nét của Windows (Segoe Fluent Icons), ví dụ "\uE721" là kính lúp.</summary>
    public static TextBlock Glyph(string glyph, double size = 15, string brush = "")
    {
        var t = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        if (brush != "") t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    /// <summary>Icon hoạt hình trong Assets/office, ví dụ "icon_folder.png".</summary>
    public static Image Picture(string file, double size = 28)
    {
        var i = new Image { Source = Art.Get(file), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
        return i;
    }

    /// <summary>Chân dung nhân viên trong khung vuông bo góc. File ví dụ "designer_1.png".</summary>
    public static Border Portrait(string file, double size = 52, string color = "#8FD3C7")
    {
        var b = new Border { Width = size, Height = size, CornerRadius = new(size / 4.5), BorderThickness = new(2.5), Background = Art.Frozen(color), VerticalAlignment = VerticalAlignment.Top,
            Child = new Border { CornerRadius = new(size / 4.5 - 2.5), Background = Art.Face(file) } };
        RenderOptions.SetBitmapScalingMode(b.Child, BitmapScalingMode.HighQuality);
        b.SetResourceReference(Border.BorderBrushProperty, "InkBrush");
        return b;
    }

    /// <summary>Nhãn trạng thái dạng viên thuốc. Brush: ReadyBrush, WarningBrush, DangerBrush, AccentBrush, MutedBrush.</summary>
    public static Border Badge(string text, string brush = "MutedBrush")
    {
        var b = new Border { CornerRadius = new(10), Padding = new(9, 1, 9, 2), BorderThickness = new(1.5), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Child = Text(text, 12.5, true, brush, false) };
        b.SetResourceReference(Border.BorderBrushProperty, brush);
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        return b;
    }

    // ---- Bố cục ----

    /// <summary>Xếp dọc, cách nhau gap.</summary>
    public static StackPanel Stack(double gap, params UIElement?[] children) => Fill(new StackPanel(), gap, children);

    /// <summary>Xếp ngang, cách nhau gap. Không xuống dòng.</summary>
    public static StackPanel Row(double gap, params UIElement?[] children) => Fill(new StackPanel { Orientation = Orientation.Horizontal }, gap, children);

    static StackPanel Fill(StackPanel p, double gap, UIElement?[] children)
    {
        foreach (var c in children.OfType<UIElement>())
        {
            if (p.Children.Count > 0 && c is FrameworkElement f)
                f.Margin = p.Orientation == Orientation.Vertical ? new(f.Margin.Left, f.Margin.Top + gap, f.Margin.Right, f.Margin.Bottom) : new(f.Margin.Left + gap, f.Margin.Top, f.Margin.Right, f.Margin.Bottom);
            p.Children.Add(c);
        }
        return p;
    }

    /// <summary>Phần chính chiếm chỗ còn lại, phần phải ôm vừa nội dung. Dùng cho dòng "chữ ... nút".</summary>
    public static Grid Split(UIElement main, UIElement right, double gap = 12)
    {
        var g = Columns(gap, (new(1, GridUnitType.Star), main), (GridLength.Auto, right));
        return g;
    }

    /// <summary>Chia cột, ví dụ Columns(16, (new(320), danhSach), (new(1, GridUnitType.Star), chiTiet)).</summary>
    public static Grid Columns(double gap, params (GridLength Width, UIElement Child)[] columns)
    {
        var g = new Grid();
        foreach (var (width, child) in columns)
        {
            if (g.ColumnDefinitions.Count > 0) g.ColumnDefinitions.Add(new() { Width = new(gap) });
            Grid.SetColumn(child, g.ColumnDefinitions.Count);
            g.ColumnDefinitions.Add(new() { Width = width });
            g.Children.Add(child);
        }
        return g;
    }

    /// <summary>Chia hàng, ví dụ Rows(12, (GridLength.Auto, thanhCongCu), (new(1, GridUnitType.Star), danhSach)).</summary>
    public static Grid Rows(double gap, params (GridLength Height, UIElement Child)[] rows)
    {
        var g = new Grid();
        foreach (var (height, child) in rows)
        {
            if (g.RowDefinitions.Count > 0) g.RowDefinitions.Add(new() { Height = new(gap) });
            Grid.SetRow(child, g.RowDefinitions.Count);
            g.RowDefinitions.Add(new() { Height = height });
            g.Children.Add(child);
        }
        return g;
    }

    /// <summary>Lưới thẻ đều nhau, tự đổi số cột theo bề rộng để mỗi thẻ rộng ít nhất minWidth.</summary>
    public static CardGrid Tiles(double minWidth, double gap, IEnumerable<UIElement> children)
    {
        var g = new CardGrid { MinItemWidth = minWidth, Gap = gap };
        foreach (var c in children) g.Children.Add(c);
        return g;
    }

    public static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Padding = new(0, 0, 12, 0)
    };

    /// <summary>Khung cả trang: đầu trang cố định, thân trang chiếm phần còn lại. scroll = true thì thân trang tự cuộn.</summary>
    public static Grid Page(string title, string subtitle, UIElement? actions, UIElement body, bool scroll = true)
    {
        var words = Stack(0, Heading(title, 26), subtitle == "" ? null : Muted(subtitle, 13.5));
        return Rows(14, (GridLength.Auto, actions == null ? words : Split(words, actions, 20)), (new(1, GridUnitType.Star), scroll ? Scroll(body) : body));
    }

    public static Border Card(UIElement child, double padding = 16)
    {
        var b = new Border { Child = child };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        b.Padding = new(padding, padding - 2, padding, padding);
        return b;
    }

    /// <summary>Thẻ có tiêu đề, dòng phụ bên phải là tuỳ chọn.</summary>
    public static Border Card(string heading, UIElement body, UIElement? right = null) =>
        Card(Rows(10, (GridLength.Auto, right == null ? Heading(heading) : Split(Heading(heading), right)), (new(1, GridUnitType.Star), body)));

    /// <summary>Thẻ bấm được cả vùng. selected thì có viền nhấn.</summary>
    public static Button ClickCard(UIElement child, string name, Action click, bool selected = false, double padding = 14)
    {
        var b = new Button { Content = child, Padding = new(padding), Tag = selected ? "on" : null, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top };
        b.SetResourceReference(FrameworkElement.StyleProperty, "CardButton");
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => Try(click);
        return b;
    }

    /// <summary>Ô số liệu: icon, con số lớn và nhãn.</summary>
    public static Border Stat(string icon, string value, string label) =>
        Card(Columns(12, (GridLength.Auto, Picture(icon, 40)), (new(1, GridUnitType.Star), Stack(-3, Heading(value, 23), Muted(label)))), 14);

    /// <summary>Trạng thái rỗng: hình, tiêu đề, giải thích và nút để bắt đầu.</summary>
    public static StackPanel Empty(string icon, string title, string hint, UIElement? action = null)
    {
        var h = Heading(title);
        var m = Muted(hint, 14);
        m.MaxWidth = 440;
        h.TextAlignment = m.TextAlignment = TextAlignment.Center;
        var p = Stack(8, Picture(icon, 72), h, m, action);
        foreach (FrameworkElement c in p.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
        p.VerticalAlignment = VerticalAlignment.Center;
        p.HorizontalAlignment = HorizontalAlignment.Center;
        p.Margin = new(20, 28, 20, 28);
        return p;
    }

    /// <summary>Thanh tiến độ, value từ 0 tới 1.</summary>
    public static Border Bar(double value, string brush = "ReadyBrush", string name = "Tiến độ")
    {
        value = Math.Clamp(value, 0, 1);
        var fill = new Border { CornerRadius = new(4) };
        fill.SetResourceReference(Border.BackgroundProperty, brush);
        var b = new Border { Height = 12, CornerRadius = new(6), BorderThickness = new(2), Child = Columns(0, (new(value, GridUnitType.Star), fill), (new(1 - value, GridUnitType.Star), new Border())) };
        b.SetResourceReference(Border.BorderBrushProperty, "InkBrush");
        b.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        AutomationProperties.SetName(b, $"{name}: {value:P0}");
        return b;
    }

    public static Border Line()
    {
        var b = new Border { Height = 1.5 };
        b.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
        return b;
    }

    // ---- Nút và ô nhập ----

    static void Try(Action action) { try { action(); } catch (Exception e) { OnError(e); } }

    /// <summary>style: SecondaryButton, PrimaryButton, DangerButton, LinkButton. glyph là biểu tượng nét, có thể bỏ trống.</summary>
    public static Button Button(string text, Action click, string style = "SecondaryButton", string glyph = "")
    {
        var b = new Button { VerticalAlignment = VerticalAlignment.Center, Content = glyph == "" ? new TextBlock { Text = text } : Row(8, Glyph(glyph), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }) };
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => Try(click);
        return b;
    }

    public static Button Primary(string text, Action click, string glyph = "") => Button(text, click, "PrimaryButton", glyph);

    /// <summary>Nút chỉ có biểu tượng; name hiện khi rê chuột và cho trình đọc màn hình.</summary>
    public static Button IconButton(string glyph, string name, Action click)
    {
        var b = new Button { Content = Glyph(glyph, 16), ToolTip = name, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => Try(click);
        return b;
    }

    /// <summary>Nút ba chấm mở danh sách thao tác phụ. Thao tác nguy hiểm để cuối.</summary>
    public static Button Menu(string name, params (string Text, Action Click)[] items)
    {
        Button b = null!;
        b = IconButton("\uE712", name, () =>
        {
            var m = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (text, click) in items)
            {
                var i = new MenuItem { Header = text };
                i.Click += (_, _) => Try(click);
                m.Items.Add(i);
            }
            m.IsOpen = true;
        });
        return b;
    }

    /// <summary>Ô nhập có chữ mờ gợi ý. changed chạy mỗi lần gõ.</summary>
    public static TextBox Input(string placeholder, string value = "", Action<string>? changed = null, bool multiline = false)
    {
        var t = new TextBox { Text = value, Tag = placeholder, AcceptsReturn = multiline, TextAlignment = TextAlignment.Left, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center };
        if (multiline) { t.MinHeight = 76; t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
        AutomationProperties.SetName(t, placeholder);
        if (changed != null) t.TextChanged += (_, _) => changed(t.Text);
        return t;
    }

    /// <summary>Nhãn phía trên một ô nhập, kèm dòng giải thích nếu cần.</summary>
    public static StackPanel Field(string label, UIElement control, string hint = "")
    {
        AutomationProperties.SetName(control, label);
        return Stack(4, Text(label, 13.5, true), control, hint == "" ? null : Muted(hint, 12.5));
    }

    public static ComboBox Choice(IEnumerable<string> items, int selected, Action<int>? changed = null)
    {
        var c = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected };
        if (changed != null) c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) Try(() => changed(c.SelectedIndex)); };
        return c;
    }

    /// <summary>Hộp thoại nhập liệu. ok trả về null nếu xong, hoặc câu báo lỗi để hiện ngay trong hộp thoại và giữ nó mở.</summary>
    public static void Dialog(Window owner, string title, UIElement body, string okText, Func<Task<string?>> ok, double width = 520)
    {
        var w = new Window { Owner = owner, Title = title, Width = width, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, FontFamily = owner.FontFamily, FontSize = owner.FontSize };
        w.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        var error = Text("", 13.5, false, "DangerBrush");
        error.Visibility = Visibility.Collapsed;
        var cancel = Button("Huỷ", w.Close);
        cancel.IsCancel = true;
        Button go = null!;
        go = Primary(okText, async () =>
        {
            go.IsEnabled = false;
            string? problem;
            try { problem = await ok(); }
            catch (Exception e) { problem = e.Message; }
            go.IsEnabled = true;
            if (problem == null) { w.Close(); return; }
            error.Text = problem;
            error.Visibility = Visibility.Visible;
        });
        go.IsDefault = true;
        var buttons = Row(8, cancel, go);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        w.Content = new Border { Padding = new(22, 16, 22, 20), Child = Stack(14, Heading(title, 21), body, error, buttons) };
        w.Loaded += (_, _) => w.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        w.ShowDialog();
    }

    /// <summary>"3 phút trước", "hôm qua 14:05", "12/11/2026".</summary>
    public static string Ago(DateTimeOffset when)
    {
        var t = when.LocalDateTime;
        var d = DateTime.Now - t;
        return d.TotalMinutes < 1 ? "vừa xong" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} phút trước" : t.Date == DateTime.Today ? $"hôm nay {t:HH:mm}"
            : t.Date == DateTime.Today.AddDays(-1) ? $"hôm qua {t:HH:mm}" : t.ToString("dd/MM/yyyy");
    }
}

/// <summary>Lưới thẻ rộng bằng nhau; các thẻ cùng hàng cao bằng nhau.</summary>
sealed class CardGrid : Panel
{
    public double MinItemWidth = 280, Gap = 12;

    int Count(double width) => double.IsInfinity(width) ? Math.Max(1, InternalChildren.Count) : Math.Max(1, (int)((width + Gap) / (MinItemWidth + Gap)));

    protected override Size MeasureOverride(Size space)
    {
        var n = Count(space.Width);
        var w = double.IsInfinity(space.Width) ? MinItemWidth : Math.Max(0, (space.Width - Gap * (n - 1)) / n);
        double height = 0;
        for (var i = 0; i < InternalChildren.Count; i += n)
        {
            double row = 0;
            for (var k = i; k < Math.Min(i + n, InternalChildren.Count); k++)
            {
                InternalChildren[k].Measure(new(w, double.PositiveInfinity));
                row = Math.Max(row, InternalChildren[k].DesiredSize.Height);
            }
            height += row + (i > 0 ? Gap : 0);
        }
        return new(double.IsInfinity(space.Width) ? n * w + (n - 1) * Gap : space.Width, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var n = Count(size.Width);
        var w = Math.Max(0, (size.Width - Gap * (n - 1)) / n);
        double y = 0;
        for (var i = 0; i < InternalChildren.Count; i += n)
        {
            var row = Enumerable.Range(i, Math.Min(n, InternalChildren.Count - i)).Max(k => InternalChildren[k].DesiredSize.Height);
            for (var k = i; k < Math.Min(i + n, InternalChildren.Count); k++) InternalChildren[k].Arrange(new((k - i) * (w + Gap), y, w, row));
            y += row + Gap;
        }
        return size;
    }
}
