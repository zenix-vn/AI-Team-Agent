using AiTeam.Core;
using AiTeam.Office;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace AiTeam;

public partial class MainWindow
{
    readonly Button RefreshButton = Ui.Primary("Kiểm tra lại", () => { }, "\uE72C");
    readonly ContentControl _preferences = new();
    int _category;
    Task _writing = Task.CompletedTask;

    void InitializePreferences()
    {
        RefreshButton.Click += Refresh_Click;
        Loaded += (_, _) =>
        {
            RoundsBox.SelectionChanged += (_, _) => Guard(SaveSettings);
            ParallelBox.SelectionChanged += (_, _) => Guard(SaveSettings);
            ApproveBox.Checked += (_, _) => Guard(SaveSettings);
            ApproveBox.Unchecked += (_, _) => Guard(SaveSettings);
        };
        Closed += (_, _) => _writing.GetAwaiter().GetResult();
    }

    void PersistSettings()
    {
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(_s))!;
        var previous = _writing;
        _writing = Task.Run(async () =>
        {
            await previous;
            try { snapshot.Save(); }
            catch (Exception ex) { _ = Dispatcher.BeginInvoke(() => { if (IsLoaded) Report(ex); }); }
        });
    }

    void SettingsVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (SettingsHost.IsVisible) SettingsHost.Content = SettingsPage();
    }

    FrameworkElement SettingsPage()
    {
        string[] titles = ["Giao diện", "Thành viên AI", "Quy trình", "Telegram", "Dữ liệu", "Giới thiệu"];
        string[] icons = ["icon_palette.png", "icon_people.png", "icon_clipboard.png", "icon_bell.png", "icon_folder.png", "icon_home.png"];
        var nav = new StackPanel();
        void Select(int index)
        {
            _category = index;
            nav.Children.Clear();
            for (int i = 0; i < titles.Length; i++)
            {
                int n = i;
                var choice = Ui.ClickCard(Ui.Row(8, Ui.Picture(icons[i], 24), Ui.Text(titles[i], 14, i == index)),
                    titles[i], () => Select(n), i == index, 12);
                choice.Margin = new(0, 0, 0, 8);
                nav.Children.Add(choice);
            }
            _preferences.Content = null;
            _preferences.Content = Ui.Scroll(index switch
            {
                0 => Appearance(),
                1 => AgentPreferences(),
                2 => WorkflowPreferences(),
                TelegramCategory => TelegramPreferences(),
                4 => StoragePreferences(),
                _ => AboutTeam()
            });
        }
        if (_preferences.Parent is Panel old) old.Children.Remove(_preferences);
        Select(_category);
        var body = Ui.Columns(20, (new(176), nav), (new(1, GridUnitType.Star), _preferences));
        // Giới hạn bề ngang nhưng vẫn bám lề trái như các trang khác.
        var frame = new Grid();
        frame.ColumnDefinitions.Add(new() { MaxWidth = 956 });
        frame.Children.Add(body);
        return Ui.Page("Cài đặt", "Các thay đổi được lưu tự động.", null, frame, false);
    }

    FrameworkElement Appearance()
    {
        var group = new ContentControl();
        void Draw()
        {
            Button Option(string key, string title, string glyph, string paper, string ink, (string Paper, string Ink)? sample = null)
            {
                var preview = new Border { CornerRadius = new(8), Padding = new(12), Height = 88 };
                preview.SetResourceReference(Border.BackgroundProperty, paper);
                var mark = Ui.Glyph(glyph, 28, ink);
                mark.HorizontalAlignment = HorizontalAlignment.Center;
                var stripe = new Border { Height = 6, CornerRadius = new(3), Width = 44 };
                stripe.SetResourceReference(Border.BackgroundProperty, ink);
                if (sample is { } fix) (preview.Background, mark.Foreground, stripe.Background) = (Art.Frozen(fix.Paper), Art.Frozen(fix.Ink), Art.Frozen(fix.Ink));
                preview.Child = Ui.Stack(12, mark, stripe);
                var selected = _s.Theme == key || key == "System" && _s.Theme is not ("Light" or "Dark");
                return Ui.ClickCard(Ui.Stack(12, preview, Ui.Split(Ui.Text(title, 14, true),
                    Ui.Glyph(selected ? "\uE73E" : "\uEA3A", 16, selected ? "AccentBrush" : "MutedBrush"), 4)), title, () =>
                {
                    _s.Theme = key;
                    Theme.Apply(key);
                    SaveSettings();
                    Draw();
                }, selected, 12);
            }
            group.Content = Ui.Columns(12,
                (new(1, GridUnitType.Star), Option("System", "Theo hệ thống", "\uE7F8", "RaisedBrush", "TextBrush")),
                (new(1, GridUnitType.Star), Option("Light", "Sáng", "\uE706", "OnAccentBrush", "AccentBrush", ("#FBEDD6", "#C4460E"))),
                (new(1, GridUnitType.Star), Option("Dark", "Tối", "\uE708", "InkBrush", "WarningBrush", ("#2A1E36", "#F4D17A"))));
        }
        Draw();
        return Ui.Stack(16, Ui.Heading("Giao diện", 21), group,
            Ui.Muted("Chọn Theo hệ thống để AI Team đổi màu cùng Windows."));
    }
    FrameworkElement AgentPreferences()
    {
        var cards = new StackPanel();
        foreach (var v in _agents.Values)
        {
            foreach (FrameworkElement item in new FrameworkElement[] { v.Status, v.Enabled, v.Action })
                if (item.Parent is Panel parent) parent.Children.Remove(item);
                else if (item.Parent is Border badgeParent) badgeParent.Child = null;
            const string auto = "Tự chọn theo việc";
            var names = _catalog.Models.Where(m => m.Agent == v.Kind).Select(m => m.Id).Prepend(auto);
            var model = Ui.Choice(names.Append(v.Model.Text).Where(x => x.Length > 0).Distinct(), -1);
            model.IsEditable = true;
            model.Text = v.Model.Text.Length == 0 ? auto : v.Model.Text;
            model.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((sender, args) =>
            {
                if (args.OriginalSource is not TextBox editor) return;
                var value = editor.Text.Trim() == auto ? "" : editor.Text.Trim();
                if (value == v.Model.Text) return;
                v.Model.Text = value;
                Guard(SaveSettings);
            }));
            var path = Ui.Muted(v.Exe ?? "Chưa tìm thấy công cụ dòng lệnh.", 13, false);
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            path.ToolTip = v.Exe;
            var heading = Ui.Split(Ui.Text(CliLocator.Name(v.Kind), 18, true, "Agent" + v.Kind), v.Enabled);
            var badge = Ui.Badge("", "MutedBrush");
            badge.SetBinding(Border.BorderBrushProperty, new Binding("Foreground") { Source = v.Status });
            badge.Child = v.Status;
            var card = Ui.Card(Ui.Stack(8, heading, Ui.Split(Ui.Stack(4, badge, path), v.Action),
                new Expander { Header = "Nâng cao", Content = Ui.Field("Luôn dùng model", model, "Chọn trong danh sách hoặc nhập tên model.") }));
            card.Margin = new(0, 0, 0, 12);
            cards.Children.Add(card);
        }
        if (RefreshButton.Parent is Panel panel) panel.Children.Remove(RefreshButton);
        return Ui.Stack(12, Ui.Split(Ui.Heading("Thành viên AI", 21), RefreshButton), cards);
    }

    FrameworkElement WorkflowPreferences()
    {
        var approve = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Style = (Style)SettingsHost.Resources["ParticipationSwitch"] };
        approve.SetBinding(CheckBox.IsCheckedProperty, new Binding("IsChecked") { Source = ApproveBox, Mode = BindingMode.TwoWay });
        ComboBox Mirror(ComboBox box)
        {
            var choice = Ui.Choice(box.Items.Cast<ComboBoxItem>().Select(x => x.Content.ToString()!), box.SelectedIndex);
            choice.Width = 84;
            choice.SetBinding(ComboBox.SelectedIndexProperty, new Binding("SelectedIndex") { Source = box, Mode = BindingMode.TwoWay });
            return choice;
        }
        return Ui.Stack(12, Ui.Heading("Quy trình", 21),
            Setting("Trình tôi duyệt", "Công ty dừng chờ bạn ở ba chỗ: hồ sơ thiết kế dự án, giao diện, và sản phẩm trước khi bàn giao.", approve),
            Setting("Số vòng sửa tối đa", "Chọn 0 để bỏ qua bước sửa sau khi kiểm tra.", Mirror(RoundsBox)),
            Setting("Số người làm cùng lúc", "Càng nhiều người cùng làm, máy càng bận và hạn mức càng nhanh hết.", Mirror(ParallelBox)));
    }

    static Border Setting(string label, string hint, Control control)
    {
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        return Ui.Card(Ui.Split(Ui.Stack(4, Ui.Text(label, 15, true), Ui.Muted(hint)), control));
    }

    FrameworkElement StoragePreferences()
    {
        TextBlock Size(string folder)
        {
            var label = Ui.Muted("Đang tính…");
            label.Loaded += async (_, _) =>
            {
                try
                {
                    var bytes = await Task.Run(() => !Directory.Exists(folder) ? 0L :
                        new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
                        {
                            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
                        }).Sum(f => f.Length));
                    if (label.IsVisible) label.Text = bytes >= 1048576 ? $"{bytes / 1048576d:N1} MB" : bytes >= 1024 ? $"{bytes / 1024d:N1} KB" : $"{bytes} B";
                }
                catch (Exception ex) { if (label.IsVisible) { label.Text = "Không đọc được"; label.ToolTip = ex.Message; } }
            };
            return label;
        }
        var path = Ui.Muted(Settings.Dir, 14, false);
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        path.ToolTip = Settings.Dir;
        return Ui.Stack(12, Ui.Heading("Dữ liệu", 21), Ui.Card("Thư mục AI Team", Ui.Stack(16, path,
            Ui.Split(Ui.Text("Bản sao làm việc"), Size(Storage)), Ui.Line(),
            Ui.Split(Ui.Text("Nhật ký"), Size(Path.Combine(Settings.Dir, "nhat-ky"))),
            Ui.Primary("Mở thư mục", () => OpenLocation(Settings.Dir)))));
    }

    static void OpenLocation(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    const int AboutCategory = 5;

    FrameworkElement AboutTeam()
    {
        var assembly = typeof(MainWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString();
        const string url = "https://github.com/" + Repository;
        return Ui.Stack(12, Ui.Card(Ui.Stack(16, Ui.Row(12, Ui.Picture("icon_home.png", 64), Ui.Stack(4, Ui.Heading("AI Team", 24), Ui.Muted("Phiên bản " + version))),
            Ui.Text("Claude, ChatGPT và Gemini cùng phân tích, thiết kế và phát triển phần mềm theo yêu cầu của bạn."),
            Ui.Line(), Ui.Split(Ui.Text("Giấy phép MIT"), Ui.Button("Xem trên GitHub", () =>
                OpenLocation(url), "LinkButton")))), UpdateCard());
    }
}
