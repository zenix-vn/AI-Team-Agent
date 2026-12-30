using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AiTeam.Core;
using AiTeam.Views;

namespace AiTeam;

public partial class MainWindow
{
    int _historyResultFilter;
    int _historyGen;
    int _historyDetailGen;
    string? _selectedHistoryLog;

    sealed record HistoryRow(HistoryEntry Entry, DateTime LocalTime);
    sealed record LogSection(string Title, string Body);

    FrameworkElement HistoryPage()
    {
        var gen = ++_historyGen;
        var host = new Grid();
        host.Children.Add(Ui.Empty("icon_hourglass.png", "Đang đọc lịch sử…", ""));
        var page = Ui.Page("Lịch sử", "Các lượt làm việc đã lưu", null, host, scroll: false);
        LoadHistoryAsync(page, host, gen);
        return page;
    }

    async void LoadHistoryAsync(FrameworkElement root, Grid host, int gen)
    {
        List<HistoryRow> all;
        try
        {
            all = await Task.Run(() => _history.Read()
                .Select(e => new HistoryRow(e, e.Run?.Started.LocalDateTime ?? File.GetLastWriteTime(e.LogPath)))
                .ToList());
        }
        catch (Exception ex)
        {
            if (!IsHistoryPageCurrent(root, gen)) return;
            host.Children.Clear();
            host.Children.Add(Ui.Empty("icon_no.png", "Không đọc được lịch sử", ex.Message,
                Ui.Button("Thử lại", RenderPage, "SecondaryButton", "\uE72C")));
            return;
        }

        if (!IsHistoryPageCurrent(root, gen)) return;
        host.Children.Clear();

        if (all.Count == 0)
        {
            host.Children.Add(Ui.Empty(
                "icon_history.png",
                "Chưa có lượt chạy nào",
                "Khi bạn giao việc ở trang Làm việc, nhật ký từng lượt sẽ được lưu lại tại đây.",
                Ui.Button("Sang trang Làm việc", () => WorkNav.IsChecked = true, "SecondaryButton", "\uE768")));
            return;
        }

        var searchBox = Ui.Input("Tìm yêu cầu, tóm tắt…", _find);
        var projectFilter = new ComboBox();
        AutomationProperties.SetName(projectFilter, "Lọc theo dự án");
        projectFilter.Items.Add(new ComboBoxItem { Content = "Tất cả dự án", Tag = null });

        var projectPaths = all.Select(r => r.Entry.Run?.Project)
            .OfType<string>()
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => FolderDisplayName(p), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        int selectedProjectIndex = 0;
        for (int i = 0; i < projectPaths.Count; i++)
        {
            var path = projectPaths[i];
            projectFilter.Items.Add(new ComboBoxItem
            {
                Content = FolderDisplayName(path),
                ToolTip = path,
                Tag = path
            });
            if (_filter != null && string.Equals(path, _filter, StringComparison.OrdinalIgnoreCase))
                selectedProjectIndex = i + 1;
        }
        projectFilter.SelectedIndex = selectedProjectIndex;
        void SyncProjectTooltip() =>
            projectFilter.ToolTip = (projectFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "Hiển thị mọi dự án";
        SyncProjectTooltip();

        var resultFilter = Ui.Choice(["Tất cả", "Đạt", "Chưa đạt", "Dừng, lỗi"], Math.Clamp(_historyResultFilter, 0, 3));
        AutomationProperties.SetName(resultFilter, "Lọc theo kết quả");

        var filterControls = Ui.Stack(8,
            searchBox,
            Ui.Columns(8, (new(1, GridUnitType.Star), projectFilter), (new(116), resultFilter)));

        var listStack = new StackPanel();
        var listScroll = Ui.Scroll(listStack);
        var leftPane = Ui.Rows(12, (GridLength.Auto, filterControls), (new(1, GridUnitType.Star), listScroll));

        var detailHost = new Grid();
        var split = Ui.Columns(16, (new(380), leftPane), (new(1, GridUnitType.Star), detailHost));
        split.SizeChanged += (_, e) =>
        {
            var target = e.NewSize.Width < 760 ? 280.0 : 380.0;
            if (Math.Abs(split.ColumnDefinitions[0].Width.Value - target) > 0.5)
                split.ColumnDefinitions[0].Width = new GridLength(target);
        };
        host.Children.Add(split);

        int shownLimit = 80;
        List<HistoryRow> currentFiltered = [];

        void SelectEntry(HistoryRow? row)
        {
            _selectedHistoryLog = row?.Entry.LogPath;
            RenderHistoryDetail(root, detailHost, row, gen);
        }

        void RenderList(bool resetLimit)
        {
            if (resetLimit) shownLimit = 80;
            _find = searchBox.Text;
            _filter = (projectFilter.SelectedItem as ComboBoxItem)?.Tag as string;
            _historyResultFilter = Math.Max(0, resultFilter.SelectedIndex);
            SyncProjectTooltip();

            var term = _find.Trim();
            currentFiltered = all.Where(row =>
            {
                var r = row.Entry.Run;
                if (_filter != null && !string.Equals(r?.Project, _filter, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!MatchesResultFilter(r, _historyResultFilter))
                    return false;
                if (term.Length == 0) return true;
                return row.Entry.ToString().Contains(term, StringComparison.OrdinalIgnoreCase) ||
                       (r?.Summary.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);
            }).ToList();

            listStack.Children.Clear();

            if (currentFiltered.Count == 0)
            {
                listStack.Children.Add(Ui.Empty(
                    "icon_history.png",
                    "Không có lượt chạy phù hợp",
                    "Thử đổi bộ lọc hoặc từ khoá tìm kiếm.",
                    Ui.Button("Xoá bộ lọc", () =>
                    {
                        searchBox.Text = "";
                        projectFilter.SelectedIndex = 0;
                        resultFilter.SelectedIndex = 0;
                    })));
                SelectEntry(null);
                return;
            }

            var selected = currentFiltered.FirstOrDefault(x => string.Equals(x.Entry.LogPath, _selectedHistoryLog, StringComparison.OrdinalIgnoreCase))
                           ?? currentFiltered[0];
            _selectedHistoryLog = selected.Entry.LogPath;

            var visible = currentFiltered.Take(shownLimit).ToList();
            string? lastGroup = null;
            foreach (var row in visible)
            {
                var group = HistoryDateGroup(row.LocalTime);
                if (group != lastGroup)
                {
                    var label = Ui.Text(group, 12.5, true, "MutedBrush");
                    label.Margin = new(4, lastGroup == null ? 0 : 12, 0, 4);
                    listStack.Children.Add(label);
                    lastGroup = group;
                }
                var isSelected = string.Equals(row.Entry.LogPath, _selectedHistoryLog, StringComparison.OrdinalIgnoreCase);
                var itemCard = BuildHistoryListItem(row, isSelected, () =>
                {
                    _selectedHistoryLog = row.Entry.LogPath;
                    RenderList(resetLimit: false);
                });
                itemCard.Margin = new(0, 0, 0, 8);
                listStack.Children.Add(itemCard);
            }

            if (currentFiltered.Count > shownLimit)
            {
                var remaining = currentFiltered.Count - shownLimit;
                var more = Ui.Button($"Xem thêm ({remaining} lượt cũ hơn)", () =>
                {
                    shownLimit += 80;
                    RenderList(resetLimit: false);
                });
                more.HorizontalAlignment = HorizontalAlignment.Stretch;
                more.Margin = new(0, 4, 0, 8);
                listStack.Children.Add(more);
            }

            SelectEntry(selected);
        }

        searchBox.TextChanged += (_, _) => RenderList(resetLimit: true);
        projectFilter.SelectionChanged += (_, _) => RenderList(resetLimit: true);
        resultFilter.SelectionChanged += (_, _) => RenderList(resetLimit: true);
        RenderList(resetLimit: true);
    }

    bool IsHistoryPageCurrent(FrameworkElement root, int gen) =>
        gen == _historyGen &&
        Pages.Children.OfType<HistoryView>().FirstOrDefault() is { IsVisible: true } v &&
        ReferenceEquals(v.Content, root);

    static bool MatchesResultFilter(RunHistory? r, int filter) => filter switch
    {
        1 => r != null && r.Result is "Đạt" or "Xong",
        2 => r != null && r.Result is not ("Đạt" or "Xong" or "Lỗi" or "Thất bại" or "Đã dừng"),
        3 => r != null && r.Result is "Lỗi" or "Thất bại" or "Đã dừng",
        _ => true
    };

    static string ResultBrushName(string? result) => result switch
    {
        null => "MutedBrush",
        "Đạt" or "Xong" => "ReadyBrush",
        "Lỗi" or "Thất bại" => "DangerBrush",
        _ => "WarningBrush"
    };

    static string HistoryDateGroup(DateTime localTime)
    {
        var d = localTime.Date;
        var today = DateTime.Today;
        if (d == today) return "Hôm nay";
        if (d == today.AddDays(-1)) return "Hôm qua";
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        if (d >= weekStart) return "Tuần này";
        return $"Tháng {d:MM/yyyy}";
    }

    static string FolderDisplayName(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? path : leaf;
    }

    static string FormatDuration(TimeSpan d)
    {
        if (d.TotalSeconds < 1) return "< 1 giây";
        if (d.TotalMinutes < 1) return $"{(int)d.TotalSeconds} giây";
        if (d.TotalHours < 1) return $"{d.Minutes}p {d.Seconds:D2}s";
        return $"{(int)d.TotalHours}g {d.Minutes:D2}p";
    }

    static string TeamModeLabel(TeamMode mode) => mode switch
    {
        TeamMode.Company => "Công ty",
        TeamMode.AskAll => "Hỏi cả nhóm",
        _ => "Một AI"
    };

    Button BuildHistoryListItem(HistoryRow row, bool selected, Action onSelect)
    {
        var r = row.Entry.Run;
        var brush = ResultBrushName(r?.Result);
        var statusText = r?.Result ?? "Nhật ký cũ";

        var dot = new Border { Width = 8, Height = 8, CornerRadius = new(4), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Border.BackgroundProperty, brush);

        var statusLabel = Ui.Text(statusText, 12.5, true, brush, wrap: false);
        var timeText = row.LocalTime.Date == DateTime.Today
            ? row.LocalTime.ToString("HH:mm")
            : row.LocalTime.ToString("dd/MM HH:mm");
        var timeLabel = Ui.Muted(timeText, 12, wrap: false);

        var topLine = Ui.Split(Ui.Row(6, dot, statusLabel), timeLabel, 8);

        var reqText = r != null ? r.Request.Trim() : Path.GetFileNameWithoutExtension(row.Entry.LogPath);
        var reqBlock = Ui.Text(reqText, 13.5, true, "TextBrush", wrap: true);
        reqBlock.MaxHeight = 38;
        reqBlock.ToolTip = reqText;

        var metaText = r != null
            ? $"{FolderDisplayName(r.Project)} · {FormatDuration(r.Duration)}"
            : "Không có dữ liệu chi tiết";
        var metaBlock = Ui.Muted(metaText, 12, wrap: false);
        if (r != null) metaBlock.ToolTip = r.Project;

        var body = Ui.Stack(4, topLine, reqBlock, metaBlock);
        var accessName = r != null ? $"{r.Result}: {FirstLine(r.Request)}" : $"Nhật ký cũ {Path.GetFileNameWithoutExtension(row.Entry.LogPath)}";
        return Ui.ClickCard(body, accessName, onSelect, selected: selected, padding: 10);
    }

    void RenderHistoryDetail(FrameworkElement pageRoot, Grid detailHost, HistoryRow? row, int pageGen)
    {
        var detailGen = ++_historyDetailGen;
        detailHost.Children.Clear();

        if (row == null)
        {
            detailHost.Children.Add(Ui.Empty("icon_history.png", "Chưa chọn lượt chạy", "Chọn một lượt ở danh sách bên trái để xem chi tiết."));
            return;
        }

        var entry = row.Entry;
        var run = entry.Run;
        var stack = new StackPanel();

        // Đầu chi tiết: tiêu đề là yêu cầu, dòng phụ thời gian/dự án, và các nút thao tác.
        var title = run != null ? run.Request.Trim() : "Nhật ký cũ · " + Path.GetFileNameWithoutExtension(entry.LogPath);
        var titleBlock = Ui.Heading(title, 18);

        var subParts = new List<string>();
        if (run != null) subParts.Add(FolderDisplayName(run.Project));
        subParts.Add(run != null ? Ui.Ago(run.Started) : row.LocalTime.ToString("dd/MM/yyyy HH:mm"));
        var subBlock = Ui.Muted(string.Join(" · ", subParts), 13);
        subBlock.ToolTip = run != null
            ? $"{run.Project}\n{row.LocalTime:dd/MM/yyyy HH:mm}"
            : row.LocalTime.ToString("dd/MM/yyyy HH:mm");

        var actionButtons = new List<UIElement?>();
        if (run != null)
        {
            var reuseBtn = Ui.Primary("Dùng lại yêu cầu", () =>
            {
                if (!Idle) { Report(new InvalidOperationException("Hãy chờ thao tác hiện tại hoàn tất.")); return; }
                SelectProject(run.Project);
                WorkNav.IsChecked = true;
                PromptBox.Text = run.Request;
                PromptBox.Focus();
            }, "\uE72C");

            var openProjBtn = Ui.Button("Mở dự án", () =>
            {
                if (!Idle) { Report(new InvalidOperationException("Hãy chờ thao tác hiện tại hoàn tất.")); return; }
                SelectProject(run.Project);
                WorkNav.IsChecked = true;
            }, "SecondaryButton", "\uE8B7");

            if (!Idle)
            {
                reuseBtn.IsEnabled = false;
                openProjBtn.IsEnabled = false;
                reuseBtn.ToolTip = openProjBtn.ToolTip = "Hãy chờ thao tác hiện tại hoàn tất.";
            }

            actionButtons.Add(reuseBtn);
            actionButtons.Add(openProjBtn);
        }

        var menuItems = new List<(string Text, Action Click)>
        {
            ("Mở file nhật ký", () => Process.Start(new ProcessStartInfo(entry.LogPath) { UseShellExecute = true }))
        };
        if (run != null && Directory.Exists(run.Project))
        {
            menuItems.Add(("Mở thư mục dự án", () => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { run.Project } })));
        }
        actionButtons.Add(Ui.Menu("Thao tác khác", menuItems.ToArray()));

        var actionRow = Ui.Row(8, actionButtons.ToArray());
        stack.Children.Add(Ui.Card(Ui.Stack(10, Ui.Stack(2, titleBlock, subBlock), actionRow), 14));

        // Hàng số liệu (chỉ có khi Run != null).
        if (run != null)
        {
            var costValue = run.EstimatedUsd is { } usd ? Price(usd) : "Không rõ";
            var metricsGrid = Ui.Columns(10,
                (new(1.15, GridUnitType.Star), MetricCell("Kết quả", run.Result, ResultBrushName(run.Result))),
                (GridLength.Auto, VerticalDivider()),
                (new(0.9, GridUnitType.Star), MetricCell("Thời lượng", FormatDuration(run.Duration), "TextBrush")),
                (GridLength.Auto, VerticalDivider()),
                (new(1.15, GridUnitType.Star), MetricCell("Chi phí ước tính", costValue, "TextBrush",
                    "Quy đổi theo giá API để so sánh; gói thuê bao trừ vào hạn mức")),
                (GridLength.Auto, VerticalDivider()),
                (new(1.1, GridUnitType.Star), MetricCell("Chế độ", TeamModeLabel(run.Mode), "TextBrush")));
            var metricsCard = Ui.Card(metricsGrid, 12);
            metricsCard.Margin = new(0, 10, 0, 0);
            stack.Children.Add(metricsCard);

            if (!string.IsNullOrWhiteSpace(run.Summary))
            {
                var summaryCard = Ui.Card("Tóm tắt kết quả", Ui.Text(run.Summary.Trim(), 13.5));
                summaryCard.Padding = new(14, 10, 14, 12);
                summaryCard.Margin = new(0, 10, 0, 0);
                stack.Children.Add(summaryCard);
            }
        }
        else
        {
            var legacyNote = Ui.Card(Ui.Muted("Nhật ký này được lưu từ phiên bản cũ nên không có thông tin tóm tắt. Bạn vẫn có thể xem toàn bộ nội dung bên dưới.", 13.5), 14);
            legacyNote.Margin = new(0, 10, 0, 0);
            stack.Children.Add(legacyNote);
        }

        // Khu vực dòng thời gian nhật ký.
        var timelineHost = new StackPanel { Margin = new(0, 12, 0, 12) };
        timelineHost.Children.Add(Ui.Muted("Đang đọc nhật ký…", 13.5));
        stack.Children.Add(timelineHost);

        var scroller = Ui.Scroll(stack);
        detailHost.Children.Add(scroller);

        LoadLogTimelineAsync(pageRoot, timelineHost, scroller, entry.LogPath, pageGen, detailGen);
    }

    static Border MetricCell(string label, string value, string valueBrush, string? tooltip = null)
    {
        var valText = Ui.Text(value, 14.5, true, valueBrush, wrap: false);
        valText.ToolTip = tooltip ?? value;
        var cell = new Border
        {
            Background = Brushes.Transparent,
            Child = Ui.Stack(2, Ui.Muted(label, 11.5, wrap: false), valText)
        };
        if (tooltip != null) cell.ToolTip = tooltip;
        return cell;
    }

    static Border VerticalDivider()
    {
        var b = new Border { Width = 1.5, Margin = new(0, 2, 0, 2) };
        b.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
        return b;
    }

    async void LoadLogTimelineAsync(FrameworkElement pageRoot, StackPanel timelineHost, ScrollViewer scroller, string logPath, int pageGen, int detailGen)
    {
        string raw;
        try
        {
            raw = await Task.Run(() => File.ReadAllText(logPath));
        }
        catch (Exception ex)
        {
            if (!IsHistoryPageCurrent(pageRoot, pageGen) || detailGen != _historyDetailGen) return;
            timelineHost.Children.Clear();
            timelineHost.Children.Add(Ui.Empty("icon_no.png", "Không đọc được file nhật ký", ex.Message));
            return;
        }

        if (!IsHistoryPageCurrent(pageRoot, pageGen) || detailGen != _historyDetailGen) return;
        timelineHost.Children.Clear();

        var sections = SplitLogSections(raw);
        if (sections.Count == 0)
        {
            timelineHost.Children.Add(Ui.Muted("File nhật ký trống.", 13.5));
            return;
        }

        var toggles = new List<Action<bool>>();
        var expandAllBtn = Ui.Button("Mở tất cả", () => { foreach (var t in toggles) t(true); }, "LinkButton");
        var collapseAllBtn = Ui.Button("Thu gọn", () => { foreach (var t in toggles) t(false); }, "LinkButton");

        var header = Ui.Split(
            Ui.Heading($"Nhật ký chi tiết ({sections.Count} mục)", 18),
            sections.Count > 1 ? Ui.Row(4, expandAllBtn, collapseAllBtn) : new Border(),
            8);
        header.Margin = new(0, 0, 0, 12);
        timelineHost.Children.Add(header);

        for (int i = 0; i < sections.Count; i++)
        {
            var sec = sections[i];
            var openByDefault = i == 0 || sec.Title.StartsWith("Kết quả", StringComparison.OrdinalIgnoreCase);
            var (item, setOpen) = BuildTimelineSection(sec, i, sections.Count, openByDefault, scroller);
            toggles.Add(setOpen);
            timelineHost.Children.Add(item);
        }
    }

    static List<LogSection> SplitLogSections(string raw)
    {
        var result = new List<LogSection>();
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        string? currentTitle = null;
        var buffer = new List<string>();
        bool inCode = false;

        void Flush()
        {
            var body = string.Join("\n", buffer).Trim();
            if (currentTitle != null)
                result.Add(new LogSection(currentTitle, body));
            else if (body.Length > 0)
                result.Add(new LogSection("Nội dung nhật ký", body));
            buffer.Clear();
        }

        foreach (var line in lines)
        {
            if (line.StartsWith("```")) inCode = !inCode;
            if (!inCode && line.StartsWith("## "))
            {
                if (currentTitle != null || buffer.Any(l => !string.IsNullOrWhiteSpace(l))) Flush();
                currentTitle = line[3..].Trim();
                if (currentTitle == "") currentTitle = "Mục nhật ký";
                continue;
            }
            buffer.Add(line);
        }
        Flush();
        return result;
    }

    static (UIElement Element, Action<bool> SetOpen) BuildTimelineSection(LogSection sec, int index, int total, bool initialOpen, ScrollViewer parentScroll)
    {
        var isResult = sec.Title.StartsWith("Kết quả", StringComparison.OrdinalIgnoreCase);
        var dotBrush = isResult ? "ReadyBrush" : index == 0 ? "AccentBrush" : "BorderBrush";

        // Cột trái: chấm mốc và đường nối dọc của dòng thời gian.
        var dot = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new(6),
            BorderThickness = new(2),
            Margin = new(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top
        };
        dot.SetResourceReference(Border.BackgroundProperty, dotBrush);
        dot.SetResourceReference(Border.BorderBrushProperty, "InkBrush");

        var track = new Grid { Width = 20 };
        if (index < total - 1)
        {
            var line = new Border
            {
                Width = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new(0, 26, 0, -14)
            };
            line.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
            track.Children.Add(line);
        }
        track.Children.Add(dot);

        // Thẻ bên phải: tiêu đề bấm để đóng/mở, nội dung Markdown dựng khi mở.
        var chevron = Ui.Glyph(initialOpen ? "\uE70D" : "\uE76C", 12, "MutedBrush");
        var title = Ui.Text(sec.Title, 14.5, true, "TextBrush", wrap: true);
        var headerBtn = new Button
        {
            Content = Ui.Columns(8, (GridLength.Auto, chevron), (new(1, GridUnitType.Star), title)),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new(12, 10, 12, 10),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            BorderThickness = new(0),
            FocusVisualStyle = null
        };
        AutomationProperties.SetName(headerBtn, sec.Title);
        headerBtn.Template = TransparentButtonTemplate();

        var bodyHost = new Border
        {
            Padding = new(14, 0, 14, 12),
            Visibility = initialOpen ? Visibility.Visible : Visibility.Collapsed
        };

        bool rendered = false;
        void EnsureRendered()
        {
            if (rendered) return;
            rendered = true;
            if (string.IsNullOrWhiteSpace(sec.Body))
            {
                bodyHost.Child = Ui.Muted("Không có nội dung.", 13);
                return;
            }
            var section = new Section();
            AddMarkdown(section, sec.Body);
            var doc = new FlowDocument(section) { PagePadding = new(0), TextAlignment = TextAlignment.Left, FontFamily = Application.Current.MainWindow.FontFamily, FontSize = 14 };
            var rtb = new RichTextBox
            {
                Document = doc,
                IsReadOnly = true,
                IsDocumentEnabled = true,
                IsUndoEnabled = false,
                BorderThickness = new(0),
                Background = Brushes.Transparent,
                Padding = new(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            rtb.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            // Chuyển cuộn chuột ra ScrollViewer cha để không bị khựng khi cuộn qua nội dung dài.
            rtb.PreviewMouseWheel += (_, e) =>
            {
                if (e.Handled) return;
                e.Handled = true;
                parentScroll.ScrollToVerticalOffset(parentScroll.VerticalOffset - e.Delta / 3.0);
            };
            bodyHost.Child = rtb;
        }

        if (initialOpen) EnsureRendered();

        void SetOpen(bool open)
        {
            if (open) EnsureRendered();
            bodyHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = open ? "\uE70D" : "\uE76C";
        }

        headerBtn.Click += (_, _) => SetOpen(bodyHost.Visibility != Visibility.Visible);

        var card = new Border
        {
            BorderThickness = new(2),
            CornerRadius = new(12),
            Margin = new(0, 0, 0, 10),
            Child = Ui.Stack(0, headerBtn, bodyHost)
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var row = Ui.Columns(10, (GridLength.Auto, track), (new(1, GridUnitType.Star), card));
        return (row, SetOpen);
    }

    static ControlTemplate TransparentButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "B";
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("RaisedBrush"), "B"));
        template.Triggers.Add(hover);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("RaisedBrush"), "B"));
        template.Triggers.Add(focus);
        return template;
    }
}
