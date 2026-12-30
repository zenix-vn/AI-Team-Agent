using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AiTeam.Core;

namespace AiTeam.Office;

/// <summary>Lịch nghỉ của công ty: mỗi AI một thẻ, còn bao nhiêu sức, ai nghỉ tới khi nào và ai làm thay.</summary>
sealed class LeaveBoard : StackPanel
{
    string _key = "";

    public void Show(LeaveBook book, ModelCatalog catalog, IReadOnlyDictionary<AgentKind, string> forced, bool wide)
    {
        var past = book.Past.Take(wide ? 4 : 8).Select(l => $"{CliLocator.Name(l.Agent)}: {LeaveBook.Why(l.Reason)}, từ {book.Clock(l.Since)}" + (l.Until is { } u ? $" tới {book.Clock(u)}" : "")).ToList();
        var agents = Enum.GetValues<AgentKind>().Select(a => (Agent: a, Off: book.Current.Where(l => l.Agent == a).ToList(), Health: book.Health(a))).ToList();
        // Chỉ dựng lại khi có gì đổi, để không mất tiêu điểm bàn phím.
        var key = string.Join("|", past) + string.Join("|", agents.Select(x => x.Agent + string.Join(",", x.Off) + string.Join(",", x.Health))) + catalog.GetHashCode() + string.Join("|", forced) + wide;
        if (key == _key) return;
        _key = key;
        Children.Clear();

        Panel cards = wide ? new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 } : new StackPanel();
        // Ngăn hẹp thì người nghỉ lên đầu.
        foreach (var (a, off, health) in wide ? agents : agents.OrderBy(x => x.Off.Count > 0 ? 0 : 1).ToList()) cards.Children.Add(Card(a, off, health, book, catalog, forced, wide));
        Children.Add(cards);
        if (wide && past.Count > 0)
            Children.Add(new Expander { Header = "Lịch nghỉ gần đây", Margin = new(0, 8, 0, 0),
                Content = Ui.Stack(4, past.Select(p => Ui.Muted(p)).ToArray()) });
        if (past.Count > 0 && !wide)
        {
            Children.Add(Text("Đã nghỉ gần đây", 13.5, true, new(4, 10, 0, 2)));
            foreach (var p in past) Children.Add(Text(p, 12.5, false, new(4, 1, 0, 1), "MutedBrush"));
        }
    }

    static TextBlock Text(string text, double size, bool bold = false, Thickness margin = default, string? color = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = margin };
        if (color != null) t.SetResourceReference(TextBlock.ForegroundProperty, color);
        return t;
    }

    static Border Card(AgentKind a, List<Leave> off, IReadOnlyList<LimitWindow> health, LeaveBook book, ModelCatalog catalog, IReadOnlyDictionary<AgentKind, string> forced, bool wide)
    {
        string? ModelOf(Staff s) => forced.GetValueOrDefault(s.Agent) is { Length: > 0 } f ? f : catalog.Usable(s.Agent, s.Pick).Model;
        bool Away(Staff s) => book.Of(s.Agent, ModelOf(s)) != null;

        if (wide)
        {
            var tone = off.Count > 0 ? "DangerBrush" : health.Any(h => h.Used >= LeaveBook.Tired) ? "WarningBrush" : "ReadyBrush";
            var picture = off.Count > 0 ? "icon_sick.png" : tone == "WarningBrush" ? "icon_battery_low.png" : "icon_battery_full.png";
            var stateText = off.Count == 0 ? tone == "WarningBrush" ? "Sắp hết hạn mức" : "Đi làm"
                : string.Join(", ", off.Select(l => (l.Model == null ? "Nghỉ · " : l.Model + " · ") + book.When(l)));
            var panel = Ui.Stack(8, Ui.Columns(8, (new(36), Ui.Picture(picture, 36)),
                (new(1, GridUnitType.Star), Ui.Stack(0, Ui.Text(CliLocator.Name(a), 16, true, "Agent" + a), Ui.Text(stateText, 13, true, tone)))));
            foreach (var h in health)
            {
                var remaining = Math.Clamp(1 - h.Used, 0, 1);
                var caption = h.Name + (h.Model == null ? "" : " · " + h.Model);
                var meter = Ui.Bar(remaining, h.Used >= LeaveBook.Tired ? "DangerBrush" : "Agent" + a, caption);
                meter.Height = 8;
                meter.Margin = new(0, 4, 0, 4);
                meter.BorderThickness = new(1);
                meter.ToolTip = h.ResetsAt is { } reset ? "Đặt lại lúc " + book.Clock(reset) : caption;
                panel.Children.Add(Ui.Stack(4, Ui.Split(Ui.Muted(caption), Ui.Text(remaining.ToString("P0"), 13, true)), meter));
            }
            if (health.Count == 0) panel.Children.Add(Ui.Muted(a == AgentKind.Gemini ? "CLI không báo hạn mức." : "Chưa có dữ liệu hạn mức."));
            if (off.Count > 0)
            {
                var recall = Ui.Button("Gọi đi làm lại", () => book.Recall(a));
                recall.ToolTip = string.Join("\n", off.Select(l => LeaveBook.Why(l.Reason)));
                var substitutes = catalog.Staff.Where(s => s.Agent == a && Away(s)).Select(s =>
                    s.Title + ": " + (s.Backup.Select(catalog.Find).FirstOrDefault(b => b != null && !Away(b))?.Title ?? "chưa có người thay"));
                recall.ToolTip += "\n" + string.Join("\n", substitutes);
                panel.Children.Add(recall);
            }
            var tile = Ui.Card(panel, 12);
            tile.Margin = new(0, 0, a == Enum.GetValues<AgentKind>().Last() ? 0 : 12, 0);
            return tile;
        }
        var body = new StackPanel();
        var head = new DockPanel { Margin = new(0, 0, 0, 4) };
        var low = health.Any(h => h.Used >= LeaveBook.Tired);
        var icon = new Image { Source = Art.Get(off.Count > 0 ? "icon_sick.png" : low ? "icon_battery_low.png" : "icon_battery_full.png"), Width = 34, Height = 34, Margin = new(0, 0, 10, 0) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        head.Children.Add(icon);
        var name = new TextBlock { Text = CliLocator.Name(a), FontSize = 16, FontWeight = FontWeights.Bold };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFont");
        var state = off.Count == 0 ? low ? "Đang đi làm, sắp hết sức" : "Đang đi làm"
            : string.Join("\n", off.Select(l => (l.Model == null ? "" : l.Model + ": ") + Capital(LeaveBook.Why(l.Reason)) + ", " + book.When(l)));
        head.Children.Add(new StackPanel { Children = { name, Text(state, 13, off.Count > 0, default, off.Count > 0 ? "DangerBrush" : low ? "WarningBrush" : "ReadyBrush") } });
        body.Children.Add(head);

        foreach (var h in health)
        {
            var left = Math.Clamp(1 - h.Used, 0, 1);
            var label = $"Hạn mức {h.Name}{(h.Model == null ? "" : $" ({h.Model})")}: còn {left:P0}" + (h.ResetsAt is { } r ? $", hồi lúc {book.Clock(r)}" : "");
            body.Children.Add(Text(label, 12.5, false, new(0, 4, 0, 2), "MutedBrush"));
            var bar = new Grid { Height = 10 };
            bar.ColumnDefinitions.Add(new() { Width = new(left, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new() { Width = new(1 - left, GridUnitType.Star) });
            var fill = new Border { CornerRadius = new(4) };
            fill.SetResourceReference(Border.BackgroundProperty, left <= 1 - LeaveBook.Tired ? "DangerBrush" : left < 0.35 ? "WarningBrush" : "ReadyBrush");
            bar.Children.Add(fill);
            var frame = new Border { CornerRadius = new(6), BorderThickness = new(2), Child = bar };
            frame.SetResourceReference(Border.BorderBrushProperty, "InkBrush");
            frame.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
            AutomationProperties.SetName(frame, label);
            body.Children.Add(frame);
        }
        if (health.Count == 0 && off.Count == 0) body.Children.Add(Text(a == AgentKind.Gemini ? "CLI này không báo hạn mức còn lại." : "Chưa có số liệu hạn mức, sẽ có sau lượt làm việc đầu tiên.", 12.5, false, new(0, 4, 0, 0), "MutedBrush"));

        if (off.Count > 0)
        {
            var cover = catalog.Staff.Where(s => s.Agent == a && Away(s)).Select(s =>
                $"{s.Title}: " + (s.Backup.Select(catalog.Find).FirstOrDefault(b => b != null && !Away(b)) is { } b ? $"{b.Title} làm thay" : "chưa có người thay")).ToList();
            if (cover.Count > 0) body.Children.Add(Text("Bàn giao\n" + string.Join("\n", cover), 12.5, false, new(0, 8, 0, 0)));
            var back = new Button { Content = "Gọi đi làm lại", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 10, 0, 0),
                ToolTip = off[0].Reason == LeaveReason.SignedOut ? "Bấm sau khi đã đăng nhập lại" : "Bấm khi bạn biết hạn mức đã hồi, ví dụ vừa nâng gói. Chưa hồi thật thì họ sẽ lại nghỉ." };
            back.Click += (_, _) => book.Recall(a);
            body.Children.Add(back);
        }
        var card = new Border { CornerRadius = new(14), BorderThickness = new(2), Padding = new(12, 10, 12, 12), Margin = wide ? new(0, 0, 10, 0) : new(0, 8, 0, 0), Child = body };
        card.SetResourceReference(Border.BackgroundProperty, wide ? "SurfaceBrush" : "RaisedBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return card;
    }

    static string Capital(string s) => char.ToUpper(s[0]) + s[1..];
}
