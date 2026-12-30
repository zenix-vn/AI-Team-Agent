using AiTeam.Core;
using AiTeam.Office;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AiTeam;

public partial class MainWindow
{
    string? _catalogError;
    bool _catalogReady;
    readonly SemaphoreSlim _catalogLock = new(1);
    readonly StackPanel _staffBody = new();

    async Task LoadCatalog()
    {
        await _catalogLock.WaitAsync();
        try
        {
            _catalog = await Task.Run(() => File.Exists(CatalogFile)
                ? ModelCatalog.FromJson(File.ReadAllText(CatalogFile)) : ModelCatalog.Default());
            _catalogError = null;
            foreach (var (kind, models) in _models) _catalog.Available[kind] = models;
            if (IsLoaded) RenderLeaves();
        }
        catch (Exception ex) { _catalogError = ex.Message; }
        finally { _catalogLock.Release(); }
        if (!IsLoaded) return;
        _catalogReady = true;
        ShowStaff();
    }

    void StaffVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!StaffHost.IsVisible) return;
        if (StaffHost.Content == LeavePage)
        {
            StaffHost.Content = null;
            StaffHost.Content = StaffPage();
        }
        ShowStaff();
    }

    FrameworkElement StaffPage() => Ui.Page("Nhân sự", "Chọn một nhân viên để chỉnh nhiệm vụ và người làm thay.",
        Ui.Menu("Quản lý nhân sự", ("Thay AI hoặc model…", ReplaceAi), ("Nạp lại cấu hình", async () => await LoadCatalog()), ("Mở file cấu hình", OpenCatalog), ("Đưa tất cả về mặc định", ResetStaff)),
        Ui.Stack(20, LeavePage, _staffBody));

    void ShowStaff()
    {
        if (!StaffHost.IsVisible) return;
        _staffBody.Children.Clear();
        if (!_catalogReady)
        {
            _staffBody.Children.Add(Ui.Empty("icon_gear.png", "Đang kiểm tra nhân sự…", ""));
            return;
        }
        if (_catalogError != null)
        {
            _staffBody.Children.Add(Ui.Empty("icon_no.png", "Không đọc được cấu hình", _catalogError, Ui.Button("Thử lại", async () => await LoadCatalog())));
            return;
        }
        if (_catalog.Staff.Count == 0)
        {
            _staffBody.Children.Add(Ui.Empty("icon_people.png", "Chưa có nhân viên", "", Ui.Button("Dùng mặc định", ResetStaff)));
            return;
        }
        foreach (var dept in CompanyBoard.Departments.Concat(_catalog.Staff.Select(s => s.Dept)).Distinct())
        {
            var members = _catalog.Staff.Where(s => s.Dept == dept).ToArray();
            if (members.Length == 0) continue;
            var tiles = Ui.Tiles(300, 12, members.Select(m => StaffCard(m, members.Length == 1)));
            tiles.SizeChanged += (_, _) =>
            {
                var width = Math.Max(300, (tiles.ActualWidth + 12) / members.Length - 12);
                if (Math.Abs(width - tiles.MinItemWidth) < 0.1) return;
                tiles.MinItemWidth = width;
                tiles.InvalidateMeasure();
            };
            var group = Ui.Stack(8, Ui.Row(8, Ui.Heading(dept), Ui.Badge($"{members.Length} người")), tiles);
            if (_staffBody.Children.Count > 0) group.Margin = new(0, 20, 0, 0);
            _staffBody.Children.Add(group);
        }
    }

    Button StaffCard(Staff s, bool single)
    {
        var leave = OffOf(s);
        var face = Ui.Portrait(Casting.Look(s.Id) + (leave == null ? "_1.png" : "_5.png"), 56);
        face.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
        var duties = Ui.Muted(s.Duties, 13.5);
        duties.LineHeight = 20;
        duties.Height = 40;
        duties.TextTrimming = TextTrimming.WordEllipsis;
        duties.ToolTip = s.Duties;
        var state = Ui.Text(leave == null ? "Đi làm" : "Nghỉ · " + _leaves.When(leave), 13, true, leave == null ? "ReadyBrush" : "WarningBrush");
        if (leave != null)
        {
            var cover = s.Backup.Select(_catalog.Find).FirstOrDefault(b => b != null && OffOf(b) == null);
            state.ToolTip = LeaveBook.Why(leave.Reason) + "\n" + (cover == null ? "Chưa có người thay" : cover.Title + " làm thay");
        }
        var ai = Ui.Badge(CliLocator.Name(s.Agent), "Agent" + s.Agent);
        var pick = _catalog.Usable(s.Agent, s.Pick);
        var level = pick.Effort switch { "low" => "thấp", "medium" => "vừa", "high" => "cao", _ => pick.Effort };
        var model = Ui.Muted(_s.Models.GetValueOrDefault(s.Agent) is { Length: > 0 } forced ? forced + " · cố định"
            : pick.Model == null ? s.Model + " · dùng mặc định" : $"{pick.Model} · {level}", 13);
        model.ToolTip = s.Pick.ToString();
        var identity = Ui.Columns(12, (new(56), face), (new(1, GridUnitType.Star), Ui.Stack(4, Ui.Text(s.Title, 16, true), state)));
        identity.MinHeight = 60;
        var content = single
            ? (UIElement)Ui.Columns(20, (new(248), identity), (new(1, GridUnitType.Star), duties), (new(172), Ui.Stack(8, ai, model)))
            : Ui.Stack(12, identity, duties, Ui.Line(), Ui.Columns(8, (GridLength.Auto, ai), (new(1, GridUnitType.Star), model)));
        return Ui.ClickCard(content, "Sửa " + s.Title, () => EditStaff(s));
    }

    void EditStaff(Staff original)
    {
        var draft = ModelCatalog.FromJson(_catalog.ToJson());
        var defaults = ModelCatalog.Default().Find(original.Id);
        var kinds = Enum.GetValues<AgentKind>();
        var agent = Ui.Choice(kinds.Select(CliLocator.Name), Array.IndexOf(kinds, original.Agent));
        var model = new ComboBox();
        var effort = new ComboBox();
        var duties = Ui.Input("Việc phụ trách", original.Duties, multiline: true);
        duties.Height = 84;
        var backups = original.Backup.ToList();
        var options = draft.Staff.Where(s => s.Id != original.Id).ToList();
        var substitutes = Ui.Choice(options.Select(s => s.Title), -1);
        var list = new StackPanel();
        List<string> ids = [], levels = [];
        string[] all = ["low", "medium", "high"];
        AgentKind Kind() => kinds[agent.SelectedIndex];
        void UpdateEffort(string preferred)
        {
            if (model.SelectedIndex < 0) return;
            levels = all.Where(x => _catalog.Usable(Kind(), new(ids[model.SelectedIndex], x)).Model != null).ToList();
            effort.ItemsSource = levels.Select(x => x switch { "low" => "Thấp", "medium" => "Vừa", _ => "Cao" }).ToList();
            effort.SelectedIndex = levels.Count == 0 ? -1 : Math.Max(0, levels.IndexOf(preferred));
        }
        void UpdateModels(Staff value)
        {
            var models = draft.Models.Where(m => m.Agent == Kind() &&
                all.Any(x => _catalog.Usable(Kind(), new(m.Id, x)).Model != null)).ToList();
            ids = models.Select(m => m.Id).ToList();
            var labels = models.Select(m => $"{m.Id}    ·    {m.Input} / {m.Output} USD").ToList();
            if (value.Agent == Kind() && !ids.Contains(value.Model))
            {
                ids.Add(value.Model);
                labels.Add(value.Model + (_catalog.Usable(Kind(), value.Pick).Model == null ? " · không khả dụng" : " · chưa có giá"));
            }
            model.ItemsSource = labels;
            model.SelectedIndex = ids.Count == 0 ? -1 : Math.Max(0, ids.IndexOf(value.Model));
            if (model.SelectedIndex < 0) effort.ItemsSource = null;
            UpdateEffort(value.Effort);
        }
        agent.SelectionChanged += (_, _) => UpdateModels(original);
        model.SelectionChanged += (_, _) => UpdateEffort(original.Effort);
        UpdateModels(original);
        void RenderBackup()
        {
            list.Children.Clear();
            foreach (var id in backups)
            {
                var up = Ui.IconButton("\uE74A", "Ưu tiên hơn", () =>
                {
                    int i = backups.IndexOf(id);
                    if (i > 0) (backups[i - 1], backups[i]) = (backups[i], backups[i - 1]);
                    RenderBackup();
                });
                up.IsEnabled = id != backups[0];
                list.Children.Add(Ui.Split(Ui.Text($"{list.Children.Count + 1}.  {draft.Find(id)?.Title ?? id}"),
                    Ui.Row(4, up, Ui.IconButton("\uE711", "Bỏ chọn", () => { backups.Remove(id); RenderBackup(); }))));
            }
        }
        RenderBackup();
        var add = Ui.Button("Thêm", () =>
        {
            if (substitutes.SelectedIndex < 0) return;
            var id = options[substitutes.SelectedIndex].Id;
            if (!backups.Contains(id)) backups.Add(id);
            substitutes.SelectedIndex = -1;
            RenderBackup();
        });
        var reset = Ui.Button("Về mặc định", () =>
        {
            if (defaults == null) return;
            agent.SelectedIndex = Array.IndexOf(kinds, defaults.Agent);
            UpdateModels(defaults);
            duties.Text = defaults.Duties;
            backups = defaults.Backup.ToList();
            RenderBackup();
        }, "LinkButton");
        var form = Ui.Stack(12, Ui.Split(Ui.Heading(original.Title), defaults == null ? new Border() : reset),
            _cts != null ? Ui.Text("Thay đổi áp dụng từ lượt sau.", 14, true, "WarningBrush") : null,
            Ui.Columns(12, (new(1, GridUnitType.Star), Ui.Field("AI", agent)), (new(1, GridUnitType.Star), Ui.Field("Mức suy luận", effort))),
            Ui.Field("Model", model, "Giá vào / ra cho một triệu token. Danh sách mức suy luận phụ thuộc vào model."),
            Ui.Field("Việc phụ trách", duties), Ui.Field("Người làm thay theo thứ tự ưu tiên", Ui.Split(substitutes, add)), list);
        var scroll = Ui.Scroll(form);
        scroll.MaxHeight = Math.Min(500, SystemParameters.WorkArea.Height - 200);
        Ui.Dialog(this, "Sửa nhân viên", scroll, "Lưu", async () =>
        {
            if (model.SelectedIndex < 0 || effort.SelectedIndex < 0) return "Hãy chọn model và mức suy luận có thể dùng.";
            if (string.IsNullOrWhiteSpace(duties.Text)) return "Hãy nhập việc phụ trách.";
            if (_catalog.Find(original.Id) != original) return "Cấu hình vừa thay đổi. Hãy mở lại hồ sơ để sửa.";
            var index = draft.Staff.FindIndex(s => s.Id == original.Id);
            draft.Staff[index] = original with { Agent = Kind(), Model = ids[model.SelectedIndex], Effort = levels[effort.SelectedIndex],
                Duties = duties.Text.Trim(), Backup = backups.ToArray() };
            await WriteStaff(draft, false);
            return _catalogError;
        }, 556);
    }

    async Task WriteStaff(ModelCatalog catalog, bool backup)
    {
        var json = catalog.ToJson();
        await _catalogLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                ModelCatalog.FromJson(json);
                Directory.CreateDirectory(Settings.Dir);
                if (backup && File.Exists(CatalogFile)) File.Copy(CatalogFile, CatalogFile + ".bak", true);
                var temp = CatalogFile + "." + Guid.NewGuid() + ".tmp";
                try { File.WriteAllText(temp, json); File.Move(temp, CatalogFile, true); }
                finally { File.Delete(temp); }
            });
        }
        finally { _catalogLock.Release(); }
        await LoadCatalog();
    }

    async void ResetStaff()
    {
        if (!Confirm("Đưa toàn bộ nhân sự và bảng model về mặc định? Cấu hình cũ sẽ được lưu vào models.json.bak."
            + (_cts != null ? "\nThay đổi áp dụng từ lượt sau." : ""))) return;
        try { await WriteStaff(ModelCatalog.Default(), true); }
        catch (Exception ex) { if (StaffHost.IsVisible) Report(ex); }
    }

    async void OpenCatalog()
    {
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Settings.Dir);
                if (!File.Exists(CatalogFile)) File.WriteAllText(CatalogFile, ModelCatalog.Default().ToJson());
            });
            if (!StaffHost.IsVisible) return;
            Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { CatalogFile } });
            MessageBox.Show(this, "Sau khi lưu, vào Cài đặt → Thành viên AI → Kiểm tra lại để nạp cấu hình.", "Nhân sự");
        }
        catch (Exception ex) { if (StaffHost.IsVisible) Report(ex); }
    }
}
