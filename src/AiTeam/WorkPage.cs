using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AiTeam.Core;

namespace AiTeam;

/// <summary>Chạy nhóm, tiến độ, xem thay đổi, gộp hoặc bỏ.</summary>
public partial class MainWindow
{
    static string Storage => Path.Combine(Settings.Dir, "worktrees");
    readonly HistoryStore _history = new(Path.Combine(Settings.Dir, "nhat-ky"));
    CancellationTokenSource? _cts;
    Task? _running;
    Workspace? _pending;
    string? _logFile;

    // Nhóm đang chạy, đang gộp hoặc bỏ, hay đang mở lại một bản chờ.
    bool _working;
    bool Idle => !_working && !_busy && _restored;

    void UpdateControls()
    {
        RunButton.IsEnabled = Idle && !_checking;
        RunButton.Content = _checking ? "Đang kiểm tra…" : "Chạy";
        RefreshButton.IsEnabled = _cts == null && !_checking;
        BrowseButton.IsEnabled = ProjectBox.IsEnabled = Idle;
        ApplyButton.IsEnabled = Idle && _pending != null && ChangeList.HasItems;
        DiscardButton.IsEnabled = Idle && _pending != null;
        ChangeList.IsEnabled = AllFiles.IsEnabled = !_working;
        StopButton.Visibility = _cts == null ? Visibility.Collapsed : Visibility.Visible;
        StopButton.IsEnabled = _cts is { IsCancellationRequested: false };
        Studio.Fields.IsEnabled = Studio.Create.IsEnabled = RunButton.IsEnabled;
        Studio.Stop.IsEnabled = StopButton.IsEnabled;
        if (Studio.IsVisible) RefreshDesign();
    }

    void SetWorking(bool on)
    {
        _working = on;
        // Đang làm thì không nhận yêu cầu mới, nhường chỗ cho văn phòng.
        PromptArea.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        UpdateControls();
        RenderPage();
    }

    async void Run_Click(object sender, RoutedEventArgs e) => await RunTaskAsync(PromptBox.Text.Trim());

    /// <summary>merge: chỉ hợp nhất bản sao với project, không có việc mới nên task được phép rỗng.</summary>
    async Task RunTaskAsync(string task, Design? design = null, bool merge = false, bool remote = false)
    {
        if (!RunButton.IsEnabled || _cts != null) return;
        var project = Current;
        var mode = design == null ? (TeamMode)ModeBox.SelectedIndex : TeamMode.Single;
        AgentKind? builder = design?.Kind == DesignKind.Image ? AgentKind.Codex : design == null ? Worker : null;
        var ready = _agents.Values.Where(v => v.Ready).Select(v => v.Kind).ToList();

        if (task == "" && !merge && _pending is not { Unresolved.Count: > 0 }) { StatusText.Text = "Hãy nhập việc cần làm."; PromptBox.Focus(); return; }
        if (project == "" || !Directory.Exists(project)) { StatusText.Text = "Hãy chọn dự án ở phía trên."; return; }
        if (ready.Count == 0) { StatusText.Text = "Chưa có AI nào sẵn sàng. Xem Cài đặt."; return; }
        if (mode == TeamMode.Single && builder is { } w && !ready.Contains(w)) { StatusText.Text = $"{CliLocator.Name(w)} chưa sẵn sàng."; return; }

        _cts = new CancellationTokenSource();
        _run = Guid.NewGuid().ToString("N")[..12];
        string? next = null, answers = null;
        var token = _cts.Token;
        SetWorking(true);
        var done = new TaskCompletionSource();
        _running = done.Task;
        var started = DateTimeOffset.Now;
        string result = "Lỗi", summary = "";
        TeamRunner? team = null;
        Workspace? ws = null;
        _logFile = null;
        var shown = task;
        try
        {
            _s.Recent = new[] { project }.Concat(_s.Recent).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            SaveSettings();
            List<string> notes = [];
            if (_pending != null)
            {
                ws = _pending;
                StatusText.Text = "Đang cập nhật bản sao theo project…";
                var conflicts = await Task.Run(ws.SyncAsync);
                if (conflicts.Count > 0)
                {
                    if (mode == TeamMode.AskAll) mode = TeamMode.Company;
                    // Công ty tự hợp nhất trước rồi mới nhận việc mới; chế độ một AI thì gửi chung một lần.
                    shown = $"Hợp nhất {conflicts.Count} file đã thay đổi ở cả hai phía: {string.Join(", ", conflicts)}" + (task == "" ? "" : "\n\n" + task);
                    if (mode != TeamMode.Company) task = Workspace.MergePrompt(conflicts, ws.Request) + (task == "" ? "" : "\n\nVIỆC MỚI CẦN LÀM THÊM:\n" + task);
                }
                else if (task == "") { StatusText.Text = "Đã ghép xong với bản mới của project, không cần nhóm sửa. Hãy xem lại rồi gộp."; return; }
            }
            else if (mode == TeamMode.AskAll) ws = Workspace.Direct(project);
            else if (await Task.Run(() => Workspace.CanIsolateAsync(project)))
            {
                StatusText.Text = "Đang tạo bản sao làm việc…";
                if (await Task.Run(() => Workspace.HasLocalChangesAsync(project)))
                    notes.Add("Nhóm làm tiếp từ trạng thái hiện tại của project, gồm cả phần chưa commit.");
                ws = await Task.Run(() => Workspace.CreateIsolatedAsync(project, Storage, task));
                _waiting.Add(new(ws, task));
                _pending = ws;
                if (ws.Skipped.Count > 0) notes.Add("File mới trên 50 MB không đưa vào bản sao: " + string.Join(", ", ws.Skipped));
            }
            else
            {
                if (design != null) throw new IOException("Thiết kế cần dự án Git có ít nhất một commit để tạo bản sao.");
                if (!Confirm("Project này chưa có git (hoặc chưa có commit nào), nên AI sẽ sửa thẳng vào thư mục:\n\n" + project +
                        "\n\nApp không hoàn tác được. Vẫn chạy?")) { StatusText.Text = "Đã huỷ."; return; }
                ws = Workspace.Direct(project);
            }
            token.ThrowIfCancellationRequested();

            var existing = design?.Files(ws.WorkDir).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _logFile = _history.CreateLog();
            foreach (var v in _agents.Values) v.Live.Clear();
            var company = mode == TeamMode.Company;
            StartProgress();
            ProgressCard.Visibility = company ? Visibility.Collapsed : Visibility.Visible;
            LiveTab.Visibility = company ? Visibility.Collapsed : Visibility.Visible;
            Tabs.SelectedIndex = company ? 0 : 1;
            var dossier = _board?.Brief?.ToText();
            if (company) StartCompany();
            AddStage("Bạn", shown);
            var absent = _agents.Values.Where(v => v.Enabled.IsChecked == true && !v.Ready).Select(v => CliLocator.Name(v.Kind)).ToList();
            if (mode != TeamMode.Single && absent.Count > 0) notes.Add(string.Join(", ", absent) + " chưa sẵn sàng nên không tham gia lượt này.");
            if (notes.Count > 0) AddStage("Lưu ý", string.Join("\n", notes));
            StatusText.Text = company ? "Công ty đang làm việc…" : "Nhóm đang làm việc…";

            var options = new TeamOptions(mode, builder, ready, RoundsBox.SelectedIndex, _s.Models, null, _catalog, ParallelBox.SelectedIndex + 1, dossier, _leaves, _book, _s.Improve);
            team = new TeamRunner(_runner,
                (k, ev) => { if (!company) Dispatcher.BeginInvoke(() => AddLive(k, ev)); },
                (t, b) =>
                {
                    if (t.EndsWith(" trả lời")) answers += $"# {t}\n{b}\n\n";
                    Dispatcher.Invoke(() => AddStage(t, b));
                },
                step => Dispatcher.Invoke(() => UpdateProgress(step)),
                b => { var old = _board; _board = b; ReportStep(old, b); }, AddWork, ApproveBox.IsChecked == true ? AskClientAsync : null);
            var r = await Task.Run(() => team.RunAsync(task, ws, options, token));
            if (design != null && r.Outcome != Outcome.Failed) await VerifyDesign(design, ws, existing!);
            result = r.Outcome switch
            {
                Outcome.Approved => "Đạt", Outcome.NotApproved => "Chưa đạt review", Outcome.NotReviewed => "Chưa được review",
                Outcome.Failed => "Thất bại", _ => "Xong"
            };
            summary = r.Summary;
            AddStage("Kết quả: " + result, summary);
            StatusText.Text = $"{result}. {summary}";
            if (r.Outcome != Outcome.Answered) answers = null;
            next = r.NextBrief;
            // Việc giao từ Telegram không đụng tới điều đang gõ dở trên máy.
            var free = !remote || PromptBox.Text.Trim() == "";
            if (design == null && r.Outcome != Outcome.Failed && free) PromptBox.Clear();
            if (r.NextBrief is { Length: > 0 } brief && free)
            {
                PromptBox.Text = "Làm tiếp phần giám đốc còn yêu cầu sửa:\n\n" + brief;
                StatusText.Text += " Phần còn lại đã điền sẵn ở ô giao việc, bấm Chạy để nhóm làm tiếp.";
            }
        }
        catch (OperationCanceledException)
        {
            (result, summary) = ("Đã dừng", "Bạn đã dừng nhóm.");
            AddStage(result, summary);
            StatusText.Text = "Đã dừng.";
        }
        catch (Exception ex) { summary = ex.Message; AddStage("Lỗi", ex.Message); StatusText.Text = "Lỗi: " + ex.Message; }
        finally
        {
            StopProgress();
            if (_office.IsEnabled) StopCompany(project);
            try { if (ws is { Isolated: true }) await ShowPendingAsync(ws, keepEmpty: false); }
            catch (Exception ex) { StatusText.Text = PendingText.Text = "Không đọc được thay đổi: " + ex.Message; }
            try { if (_logFile != null) _history.Save(_logFile, new(started, _elapsed.Elapsed, project, mode, shown, result, summary, team?.EstimatedUsd)); }
            catch (Exception ex) { Report(ex); }
            _cts.Dispose();
            _cts = null;
            _run = null;
            SetWorking(false);
            Attention();
            if (remote || _logFile != null) ReportResult(result, summary, answers, next, team?.EstimatedUsd);
            done.SetResult();
        }
    }

    void Attention() { if (!IsActive) FlashWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, true); }

    [DllImport("user32.dll")]
    static extern bool FlashWindow(IntPtr handle, bool invert);

    void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_cts == null) return;
        StatusText.Text = "Đang dừng…";
        _cts.Cancel();
        UpdateControls();
    }

    // ---- Tiến độ ----

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch _elapsed = new();
    readonly ObservableCollection<StepRow> _rows = [];

    sealed class StepRow(TimeSpan start) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public StepProgress Info { get; private set; } = null!;
        public string Agent => $"{Info.Agent} · {Info.Model}";
        public string Cost => Info.Usd is { } usd ? Price(usd) : "";
        public string Time { get; private set; } = "";
        public string State => Info.State switch
        {
            StepState.Completed => "✓ Xong", StepState.Running => "▶ Đang làm", StepState.Canceled => "■ Đã dừng", _ => "✕ Lỗi"
        };

        public void Update(StepProgress info, TimeSpan now)
        {
            Info = info;
            Time = (info.State == StepState.Running ? now - start : info.Duration).ToString(@"h\:mm\:ss");
            PropertyChanged?.Invoke(this, new(null));
        }
    }

    static string Price(double usd) => "≈ $" + usd.ToString(usd == 0 ? "0" : usd < 0.1 ? "0.0000" : "0.00", System.Globalization.CultureInfo.InvariantCulture);

    void SetupProgress()
    {
        StepList.ItemsSource = _rows;
        _timer.Tick += (_, _) => RenderProgress();
    }

    void StartProgress()
    {
        _rows.Clear();
        ProgressCard.Visibility = Visibility.Visible;
        _elapsed.Restart();
        _timer.Start();
        RenderProgress();
    }

    void StopProgress()
    {
        _elapsed.Stop();
        _timer.Stop();
        RenderProgress();
    }

    void UpdateProgress(StepProgress step)
    {
        var row = _rows.FirstOrDefault(r => r.Info.Id == step.Id);
        if (row == null)
        {
            row = new StepRow(_elapsed.Elapsed);
            row.Update(step, _elapsed.Elapsed);
            _rows.Add(row);
            StepScroll.ScrollToEnd();
        }
        else row.Update(step, _elapsed.Elapsed);
        RenderProgress();
    }

    void RenderProgress()
    {
        foreach (var row in _rows.Where(r => r.Info.State == StepState.Running)) row.Update(row.Info, _elapsed.Elapsed);
        var known = _rows.Where(r => r.Info.Usd != null).ToList();
        ProgressTotal.Text = $"Tổng thời gian {_elapsed.Elapsed:h\\:mm\\:ss}" +
            (known.Count == 0 ? "" : $"   ·   Ước tính {Price(known.Sum(r => r.Info.Usd!.Value))} theo giá API");
    }

    // ---- Thay đổi chờ gộp ----

    sealed class ChangeRow(FileChange file)
    {
        public FileChange File => file;
        public bool Include { get; set; } = true;
        public string Name => Path.GetFileName(file.Path);
        public string Where => (file.Kind switch { ChangeKind.Added => "Mới", ChangeKind.Deleted => "Xoá", _ => "Sửa" })
            + (Path.GetDirectoryName(file.Path) is { Length: > 0 } dir ? " · " + dir.Replace('\\', '/') : "");
        public string Plus => file.Binary ? "nhị phân" : file.Added > 0 ? "+" + file.Added : "";
        public string Minus => file.Removed > 0 ? "−" + file.Removed : "";
    }

    IEnumerable<ChangeRow> Rows => ChangeList.Items.Cast<ChangeRow>();

    async Task ShowPendingAsync(Workspace ws, bool keepEmpty)
    {
        var changes = await Task.Run(ws.ChangesAsync);
        if (changes.Count == 0 && !keepEmpty)
        {
            await Task.Run(ws.RemoveAsync);
            ClearPending(ws);
            return;
        }
        _pending = ws;
        ChangeList.ItemsSource = changes.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).Select(c => new ChangeRow(c)).ToList();
        ChangeList.SelectedIndex = changes.Count > 0 ? 0 : -1;
        AllFiles.IsChecked = true;
        PendingText.Text = changes.Count == 0 ? "Bản sao này chưa có thay đổi."
            : ws.Unresolved.Count > 0 ? $"{changes.Count} file thay đổi, trong đó có file vừa hợp nhất. Hãy xem kỹ rồi gộp."
            : $"{changes.Count} file thay đổi, chưa gộp vào project. Có thể nhắn tiếp để nhóm sửa thêm.";
        DiffInfo.Text = $"{changes.Count} file   +{changes.Sum(c => c.Added)}  −{changes.Sum(c => c.Removed)}";
        DiffInfo.ToolTip = "Bản sao làm việc: " + ws.WorkDir;
        PendingBar.Visibility = DiffArea.Visibility = Visibility.Visible;
        DiffEmpty.Visibility = Visibility.Collapsed;
        UpdateControls();
    }

    /// <summary>Bản sao đã được xoá hoặc gộp xong.</summary>
    void ClearPending(Workspace ws)
    {
        _waiting.RemoveAll(x => x.Workspace.WorktreeRoot == ws.WorktreeRoot);
        ws.Dispose();
        HidePending();
    }

    void HidePending()
    {
        _pending?.Dispose();
        _pending = null;
        ChangeList.ItemsSource = null;
        PendingBar.Visibility = DiffArea.Visibility = Visibility.Collapsed;
        DiffEmpty.Visibility = Visibility.Visible;
        DiffBox.Document.Blocks.Clear();
        UpdateControls();
    }

    void AllFiles_Click(object sender, RoutedEventArgs e)
    {
        var on = AllFiles.IsChecked == true;
        foreach (var row in Rows) row.Include = on;
        ChangeList.Items.Refresh();
    }

    void Include_Click(object sender, RoutedEventArgs e) => AllFiles.IsChecked = Rows.All(r => r.Include);

    async void Change_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (_pending is not { } ws || ChangeList.SelectedItem is not ChangeRow row) return;
        DiffBox.Document.Blocks.Clear();
        DiffImage.Visibility = Visibility.Collapsed;
        DiffImage.Source = null;
        try
        {
            if (row.File.Kind != ChangeKind.Deleted && Path.GetExtension(row.File.Path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp")
            {
                var image = await Task.Run(() => LoadImage(Path.Combine(ws.WorktreeRoot ?? ws.WorkDir, row.File.Path)));
                if (ws != _pending || row != ChangeList.SelectedItem) return;
                if (image != null) { DiffImage.Source = image; DiffImage.Visibility = Visibility.Visible; return; }
            }
            var diff = await Task.Run(() => ws.PreviewAsync(row.File.Path));
            if (ws == _pending && row == ChangeList.SelectedItem) ShowDiff(Workspace.SummarizeBinaryDiff(diff));
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    // Đọc hết vào bộ nhớ để không giữ file; ảnh hỏng thì trả về null và hiện như tệp nhị phân.
    static BitmapImage? LoadImage(string path)
    {
        try
        {
            using var data = new MemoryStream(File.ReadAllBytes(path));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1600;
            image.StreamSource = data;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; }
    }

    void ShowDiff(string diff)
    {
        const int max = 4000;
        var lines = diff.TrimEnd('\n').Split('\n');
        var p = new Paragraph { Margin = new(0) };
        int left = 0, right = 0;
        bool hunk = false;
        foreach (var raw in lines.Take(max))
        {
            var l = raw.TrimEnd('\r');
            if (Regex.Match(l, @"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@") is { Success: true } m)
            {
                (left, right, hunk) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), true);
                var gap = new Run($"{l}\n");
                gap.SetResourceReference(TextElement.ForegroundProperty, "MutedBrush");
                p.Inlines.Add(gap);
                continue;
            }
            if (!hunk) // phần đầu của git: tên file đã có ở danh sách bên trái
            {
                if (l.StartsWith("[Tệp nhị phân]")) p.Inlines.Add(new Run("Tệp nhị phân, không xem trước được.\n"));
                continue;
            }
            var sign = l.Length > 0 ? l[0] : ' ';
            var a = sign is '+' or '\\' ? "" : (left++).ToString();
            var b = sign is '-' or '\\' ? "" : (right++).ToString();
            var number = new Run($"{a,5} {b,5}  ");
            number.SetResourceReference(TextElement.ForegroundProperty, "MutedBrush");
            var run = new Run(l + "\n");
            if (sign == '+') run.SetResourceReference(TextElement.BackgroundProperty, "AddedBackground");
            else if (sign == '-') run.SetResourceReference(TextElement.BackgroundProperty, "RemovedBackground");
            p.Inlines.Add(number);
            p.Inlines.Add(run);
        }
        if (lines.Length > max) p.Inlines.Add(new Run($"… còn {lines.Length - max} dòng, xem trong bản sao làm việc."));
        // RichTextBox tự xuống dòng theo PageWidth, nên đặt đủ rộng cho dòng dài nhất.
        var widest = lines.Take(max).Select(l => l.Length).DefaultIfEmpty().Max() + 14;
        DiffBox.Document = new FlowDocument(p)
        {
            PageWidth = Math.Clamp(widest * DiffBox.FontSize * 0.62, 600, 12000), PagePadding = new(8),
            FontFamily = DiffBox.FontFamily, FontSize = DiffBox.FontSize, TextAlignment = TextAlignment.Left
        };
        DiffBox.ScrollToHome();
    }

    async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_pending is not { } ws || !Idle) return;
        var merge = false;
        SetWorking(true);
        try
        {
            var chosen = Rows.Where(x => x.Include).Select(x => x.File.Path).ToArray();
            if (chosen.Length == 0) { StatusText.Text = "Hãy chọn file cần gộp trong tab Thay đổi."; return; }
            var current = await Task.Run(ws.ChangesAsync);
            if (!current.ToHashSet().SetEquals(Rows.Select(x => x.File)))
            {
                await ShowPendingAsync(ws, keepEmpty: true);
                StatusText.Text = "Danh sách thay đổi vừa cập nhật. Hãy xem lại rồi gộp.";
                return;
            }
            if (chosen.Length < current.Count && !Confirm(
                $"Gộp {chosen.Length}/{current.Count} file? {current.Count - chosen.Length} file không chọn sẽ bị bỏ cùng bản sao.")) return;
            var error = await Task.Run(() => ws.ApplyAsync(chosen));
            if (error == null)
            {
                AddStage("Đã gộp", $"{chosen.Length} file đã vào {ws.ProjectDir}. App chưa commit; bạn xem lại rồi commit ở trang Git.");
                StatusText.Text = "Đã gộp vào project, chưa commit.";
                _logFile = null;
                try { await Task.Run(ws.RemoveAsync); }
                catch (Exception ex) { StatusText.Text = $"Đã gộp, nhưng chưa xoá được bản sao {ws.WorkDir}: {ex.Message}"; }
                ClearPending(ws);
                return;
            }
            StatusText.Text = "Chưa gộp được, project vẫn giữ nguyên.";
            if (ws.Conflicts.Count > 0 || ws.Unresolved.Count > 0 && error.Contains("dấu xung đột"))
                merge = Confirm($"{error}\n\nProject vẫn giữ nguyên. Để nhóm AI hợp nhất hai phần, rồi bạn xem lại và gộp?");
            else MessageBox.Show(this, "Project vẫn giữ nguyên.\n\n" + error, "Chưa gộp được", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { SetWorking(false); }
        if (!merge) return;
        WorkNav.IsChecked = true;
        // Lượt chạy tự đưa bản mới của project vào bản sao trước khi giao việc.
        await RunTaskAsync("", merge: true);
    }

    async void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (_pending is not { } ws || !Idle || !Confirm("Xoá toàn bộ thay đổi nhóm AI vừa làm? Project gốc không bị ảnh hưởng.")) return;
        SetWorking(true);
        try { await Task.Run(ws.RemoveAsync); ClearPending(ws); _logFile = null; StatusText.Text = "Đã bỏ thay đổi."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { SetWorking(false); }
    }

    // ---- Nhật ký trên màn hình ----

    bool _followLog = true;

    // Đang ở cuối thì luôn bám theo tin mới, kể cả khi bảng tiến độ cao lên làm khung này thấp đi.
    // Người dùng tự cuộn lên thì để yên.
    void TeamLog_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
            _followLog = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - 8;
        else if (_followLog) TeamLog.ScrollToEnd();
    }

    void AddStage(string title, string body)
    {
        var section = new Section { Margin = new(0, 0, 8, 10), Padding = new(16, 12, 16, 10), BorderThickness = new(1) };
        section.SetResourceReference(Block.BorderBrushProperty, "BorderBrush");
        section.SetResourceReference(TextElement.BackgroundProperty, "SurfaceBrush");
        var head = new Run(title) { FontWeight = FontWeights.SemiBold, FontSize = 15 };
        foreach (var k in Enum.GetValues<AgentKind>())
            if (title.Contains(CliLocator.Name(k), StringComparison.OrdinalIgnoreCase)) head.SetResourceReference(TextElement.ForegroundProperty, "Agent" + k);
        var time = new Run($"   {DateTime.Now:HH:mm}") { FontSize = 12 };
        time.SetResourceReference(TextElement.ForegroundProperty, "MutedBrush");
        section.Blocks.Add(new Paragraph { Inlines = { head, time }, Margin = new(0, 0, 0, 6) });
        try { AddMarkdown(section, LiveText.Verdict(body)); }
        catch (Exception) { section.Blocks.Add(new Paragraph(new Run(body))); }
        TeamEmpty.Visibility = Visibility.Collapsed;
        TeamLog.Document.Blocks.Add(section);
        if (_logFile == null) return;
        try { File.AppendAllText(_logFile, $"## {title}\n\n{body}\n\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = "Không ghi được nhật ký: " + ex.Message; }
    }

    void AddLive(AgentKind k, AgentEvent ev)
    {
        var box = _agents[k].Live;
        box.AppendText(ev.Kind switch
        {
            EventKind.Tool => $"\n› {LiveText.Tool(ev.Text)}\n", EventKind.Info => $"\n[{ev.Text}]\n",
            EventKind.Error => $"\nLỗi: {ev.Text}\n", _ => LiveText.Message(ev.Text)
        });
        // Gemini gửi chữ theo từng mẩu nên link có thể nằm vắt qua nhiều sự kiện; dọn trên đoạn cuối.
        if (ev.Kind == EventKind.Text && ev.Text.Contains(')'))
        {
            var start = Math.Max(0, box.Text.Length - 4000);
            var tail = box.Text[start..];
            if (TeamRunner.ShortLinks(tail) is var clean && clean != tail) { box.Select(start, tail.Length); box.SelectedText = clean; }
        }
        box.ScrollToEnd();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_cts != null)
        {
            e.Cancel = true;
            if (!Confirm("Nhóm AI đang làm việc. Dừng và thoát? Phần đã làm vẫn được giữ để mở lại sau.")) return;
            Stop_Click(this, new());
            if (_running != null) await _running;
            await Dispatcher.BeginInvoke(Close);
            return;
        }
        if (_working || _busy) { e.Cancel = true; StatusText.Text = "Hãy chờ thao tác hoàn tất."; return; }
        // Bản chờ tự mở lại ở lần chạy sau nên không cần hỏi.
        if (_restored) Guard(SaveSettings);
    }
}
