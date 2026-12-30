using AiTeam.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AiTeam;

public partial class MainWindow
{
    static string BranchLabel(GitStatus s)
    {
        var changed = s.Staged.Concat(s.Unstaged).Concat(s.Untracked).Concat(s.Conflicts).DistinctBy(f => f.Path).Count();
        var parts = new List<string> { "Nhánh " + (s.Branch ?? "(HEAD tách rời)") };
        if (s.Upstream == null) parts.Add("chưa đẩy lên remote");
        else if (s.Ahead + s.Behind == 0) parts.Add("khớp với " + s.Upstream);
        else parts.Add($"{s.Upstream}: {s.Ahead} commit chưa đẩy, {s.Behind} commit chưa kéo");
        parts.Add(changed == 0 ? "không có thay đổi" : $"{changed} file chưa commit");
        if (s.Conflicts.Count > 0) parts.Add($"{s.Conflicts.Count} file xung đột");
        return string.Join("   ·   ", parts);
    }

    static string StatusWord(GitFileChange f) => (f.WorkTreeStatus is '.' ? f.IndexStatus : f.WorkTreeStatus) switch
    {
        '?' or 'A' => "Mới", 'D' => "Xoá", 'R' => "Đổi tên", 'U' => "Xung đột", _ => "Sửa"
    };

    readonly Dictionary<string,string> _gitNotes = new();
    static readonly GridLength GitStar = new(1, GridUnitType.Star);

    FrameworkElement GitPage(string path)
    {
        var host = new Grid();
        host.SetResourceReference(Panel.BackgroundProperty,"BackgroundBrush");
        host.Children.Add(Ui.Muted("Đang đọc kho Git…"));
        host.Loaded += async (_, _) =>
        {
            try
            {
                var git = new GitService(path);
                var probe = await Task.Run(() => Workspace.GitAsync(path,null,"rev-parse","--show-toplevel"));
                if (!host.IsVisible) return;
                if (probe.Code != 0)
                {
                    if (!probe.Err.Contains("not a git repository",StringComparison.OrdinalIgnoreCase))
                        throw new IOException(probe.Err);
                    var init = Ui.Primary("Khởi tạo Git", () => ChangeAsync(async () =>
                    {
                        var result = await Task.Run(() => Workspace.GitAsync(path,null,"init","--initial-branch=main","--","."));
                        if (result.Code != 0) throw new IOException(result.Err);
                    }));
                    init.IsEnabled = Idle;
                    host.Children.Clear();
                    host.Children.Add(Ui.Empty("icon_branch.png","Dự án chưa có Git",
                        _working ? "Nhóm đang làm việc. Tạm khóa thao tác ghi." : "Khởi tạo kho để lưu lịch sử thay đổi.",init));
                    return;
                }
                var status = await Task.Run(() => git.StatusAsync());
                if (!host.IsVisible) return;
                var origin = await Task.Run(() => git.GetOriginAsync());
                if (!host.IsVisible) return;
                var names = (await Task.Run(() => git.BranchesAsync())).ToList();
                if (!host.IsVisible) return;
                names.Remove(status.Branch ?? "");
                names.Insert(0,status.Branch ?? "HEAD tách rời");
                names.Add("Nhánh mới…");
                var branch = Ui.Choice(names,0);
                branch.MaxDropDownHeight = 320;
                branch.IsEnabled = Idle;
                branch.ToolTip = names[0];
                branch.SelectionChanged += (_,_) =>
                {
                    int index = branch.SelectedIndex;
                    if (index <= 0) return;
                    branch.SelectedIndex = 0;
                    if (index < names.Count-1) ChangeAsync(() => Task.Run(() => git.SwitchBranchAsync(names[index])));
                    else
                    {
                        var input = Ui.Input("Tên nhánh");
                        Ui.Dialog(this,"Nhánh mới",Ui.Field("Tên nhánh",input),"Tạo và chuyển",() =>
                        {
                            var name = input.Text.Trim();
                            if (name == "") return Task.FromResult<string?>("Hãy nhập tên nhánh.");
                            ChangeAsync(() => Task.Run(() => git.CreateBranchAsync(name,true)));
                            return Task.FromResult<string?>(null);
                        });
                    }
                };
                void Connect()
                {
                    var url = Ui.Input("https://github.com/…");
                    Ui.Dialog(this,"Kết nối kho từ xa",Ui.Field("Địa chỉ kho",url),"Kết nối",() =>
                    {
                        string link = url.Text.Trim();
                        if (link == "") return Task.FromResult<string?>("Hãy dán địa chỉ kho.");
                        ChangeAsync(() => Task.Run(() => git.AddOriginAsync(link)));
                        return Task.FromResult<string?>(null);
                    });
                }
                void Fetch() => ChangeAsync(() => Task.Run(() => git.FetchAsync()));
                void Pull() => ChangeAsync(() => Task.Run(() => git.PullAsync()));
                void Push() => ChangeAsync(async () =>
                {
                    var dest = await Task.Run(() => git.DestinationAsync());
                    if (IsVisible && GitNav.IsChecked == true && Current == path && Confirm($"Đẩy {dest.Local} tới {dest.Remote} → {dest.Target}?\n{dest.Url}\nQuyền xem theo kho đích."))
                        await Task.Run(() => git.PushToAsync(dest));
                });
                List<(string,Action)> menu = [];
                if (Idle && origin != null) menu.AddRange([("Kiểm tra bản mới",Fetch),("Kéo về",Pull),("Đẩy lên",Push)]);
                if (origin != null && System.Text.RegularExpressions.Regex.Match(origin,@"^(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)([\w.-]+/[\w.-]+?)(?:\.git)?/?$",System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success:true } match)
                    menu.Add(("Mở trên GitHub",()=>OpenGitLink("https://github.com/"+match.Groups[1].Value)));
                menu.Add(("Mở thư mục",()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true})));
                menu.Add(("Tải lại",RenderPage));
                var sync = origin == null ? Ui.Button("Kết nối kho từ xa…",Connect)
                    : status.Behind > 0 ? Ui.Button($"Kéo về ({status.Behind})",Pull,glyph:"\uE896")
                    : status.Ahead > 0 || status.Upstream == null ? Ui.Button(status.Ahead > 0 ? $"Đẩy lên ({status.Ahead})" : "Đẩy lên",Push,glyph:"\uE898")
                    : Ui.Button("Kiểm tra bản mới",Fetch,glyph:"\uE72C");
                sync.IsEnabled = Idle;
                var state = origin == null ? "Chưa kết nối" : status.Upstream == null ? "Nhánh chưa đồng bộ" :
                    status.Ahead + status.Behind == 0 ? "Đã khớp với " + status.Upstream :
                    string.Join(" · ",new[]{status.Ahead > 0 ? $"{status.Ahead} commit chưa đẩy" : null,
                        status.Behind > 0 ? $"{status.Behind} commit chưa kéo" : null}.OfType<string>());
                var head = Ui.Card(Ui.Columns(12,(GridLength.Auto,Ui.Picture("icon_branch.png",36)),
                    (new(180),branch),(GitStar,Ui.Text(state,14,true,"MutedBrush",true)),
                    (GridLength.Auto,sync),(GridLength.Auto,Ui.Menu("Thao tác Git",menu.ToArray()))),12);
                var files = status.Staged.Concat(status.Unstaged).Concat(status.Untracked).Concat(status.Conflicts).DistinctBy(f=>f.Path).ToArray();
                var tabs = new TabControl { Padding = new(0), BorderThickness = new(0) };
                tabs.SetResourceReference(Control.BackgroundProperty,"BackgroundBrush");
                void Tab(string name, Func<Task<UIElement>> load)
                {
                    var slot = new Grid { Margin = new(0,12,0,0) };
                    // Nội dung tab thừa hưởng chữ đậm của tên tab nên phải trả về chữ thường.
                    System.Windows.Documents.TextElement.SetFontWeight(slot,FontWeights.Normal);
                    bool started = false;
                    slot.Loaded += async (_,_) =>
                    {
                        if (started) return;
                        started = true;
                        slot.Children.Add(Ui.Muted("Đang tải…"));
                        try
                        {
                            var view = await load();
                            if (!host.IsVisible) return;
                            slot.Children.Clear();
                            slot.Children.Add(view);
                        }
                        catch (Exception e)
                        {
                            if (!host.IsVisible) return;
                            slot.Children.Clear();
                            slot.Children.Add(Ui.Scroll(Ui.Empty("icon_no.png","Không tải được dữ liệu",e.Message,Ui.Button("Thử lại",RenderPage))));
                        }
                    };
                    tabs.Items.Add(new TabItem { Header = name, Content = slot });
                }
                Tab($"Thay đổi ({files.Length})",()=>Task.FromResult(GitChanges(path,probe.Out.TrimEnd('\r','\n'),git,status,files)));
                Tab("Lịch sử",async () =>
                {
                    var history = await Task.Run(() => git.HistoryAsync());
                    if (!host.IsVisible) return new Grid();
                    if (history.Count == 0) return Ui.Empty("icon_history.png","Chưa có commit","Chọn file trong tab Thay đổi để lưu phiên bản đầu tiên.",Ui.Button("Xem thay đổi",()=>tabs.SelectedIndex=0));
                    var list = new StackPanel();
                    foreach (var c in history)
                        list.Children.Add(Ui.Card(Ui.Split(Ui.Stack(4,Ui.Text(c.Subject,15,true),
                            Ui.Muted($"{c.Author}   ·   {c.Date.LocalDateTime.ToString("dd/MM/yyyy HH:mm") + "   ·   " + Ui.Ago(c.Date)}   ·   {c.Hash[..8]}")),
                            list.Children.Count < status.Ahead ? Ui.Badge("Chưa đẩy","WarningBrush") : Ui.Glyph("\uE81C",16,"MutedBrush")),12));
                    return Ui.Scroll(list);
                });
                Tab("GitHub",()=>GitHubPanel(host,path,status.Branch,origin));
                host.Children.Clear();
                UIElement toolbar = _working ? Ui.Stack(8,head,Ui.Text("Nhóm đang làm việc. Tạm khóa các thao tác ghi.",14,true,"WarningBrush")) : head;
                host.Children.Add(Ui.Rows(12,(GridLength.Auto,toolbar),(GitStar,tabs)));
            }
            catch (Exception e)
            {
                if (!host.IsVisible) return;
                host.Children.Clear();
                host.Children.Add(Ui.Scroll(Ui.Empty("icon_no.png","Không đọc được kho Git",e.Message,Ui.Button("Thử lại",RenderPage))));
            }
        };
        return host;
    }


    UIElement GitChanges(string path,string root,GitService git,GitStatus status,GitFileChange[] files)
    {
        if (files.Length == 0)
            return Ui.Card(Ui.Empty("icon_ok.png","Không có thay đổi","Mở thư mục dự án để thêm hoặc sửa file.",
                Ui.Button("Mở thư mục",()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true}))));
        var all = new CheckBox { Content = "Tất cả", IsChecked = true, FontWeight = FontWeights.Bold };
        var checks = new List<CheckBox>();
        var list = new StackPanel();
        var preview = new Grid();
        var message = Ui.Input("Mô tả thay đổi…",_gitNotes.GetValueOrDefault(path,""),s => _gitNotes[path]=s);
        var save = Ui.Primary("",() =>
        {
            var paths = checks.Where(c=>c.IsChecked == true).Select(c=>(string)c.Tag).ToArray();
            string note = message.Text;
            ChangeAsync(async () =>
            {
                await Task.Run(() => git.CommitAsync(note,paths));
                if (_gitNotes.GetValueOrDefault(path) == note) _gitNotes.Remove(path);
            });
        });
        void Update()
        {
            int n = checks.Count(c=>c.IsChecked == true);
            all.IsChecked = n == 0 ? false : n == files.Length ? true : null;
            save.Content = $"Commit {n} file";
            save.IsEnabled = Idle && n > 0 && !string.IsNullOrWhiteSpace(message.Text);
        }
        all.Click += (_,_) =>
        {
            foreach (var check in checks) check.IsChecked = all.IsChecked == true;
            Update();
        };
        message.TextChanged += (_,_) => Update();
        int revision = 0;
        Button? active = null;
        var staged = status.Staged.Select(x=>x.Path).ToHashSet();
        var unstaged = status.Unstaged.Select(x=>x.Path).ToHashSet();
        async void SelectFile(string file,bool index,Button tile)
        {
            if (active != null) active.Tag = null;
            active = tile;
            tile.Tag = "on";
            int id = ++revision;
            var body = new Grid { Children = { Ui.Muted("Đang đọc thay đổi…") } };
            var title = Ui.Text(file,14,true,wrap:false);
            title.ToolTip = file;
            UIElement header = title;
            if (staged.Contains(file) && unstaged.Contains(file))
                header = Ui.Stack(8,title,Ui.Choice(["Chưa đưa vào vùng chờ","Đã đưa vào vùng chờ"],index ? 1 : 0,
                    i=>SelectFile(file,i==1,tile)));
            preview.Children.Clear();
            preview.Children.Add(Ui.Rows(8,(GridLength.Auto,header),(GridLength.Auto,Ui.Line()),(GitStar,body)));
            try
            {
                var image = await Task.Run(() =>
                {
                    string full = Path.Combine(root,file);
                    if (index && unstaged.Contains(file) || Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif") || !File.Exists(full)) return null;
                    return Views.DesignView.Decode(full);
                });
                if (revision != id || !preview.IsVisible) return;
                if (image != null)
                {
                    body.Children.Clear();
                    body.Children.Add(new Image { Source = image });
                    return;
                }
                var diff = await Task.Run(()=>git.DiffAsync(file,index));
                if (revision != id || !preview.IsVisible) return;
                var content = await Task.Run(() => ParseGitLines(diff));
                if (revision != id || !preview.IsVisible) return;
                body.Children.Clear();
                body.Children.Add(content.Count == 0 ? Ui.Muted("Không có thay đổi văn bản để hiển thị.") : new GitLineList { ItemsSource = content });
            }
            catch (Exception ex)
            {
                if (revision != id || !preview.IsVisible) return;
                body.Children.Clear();
                body.Children.Add(Ui.Scroll(Ui.Text(ex.Message,14,false,"DangerBrush")));
            }
        }
        foreach (var file in files)
        {
            var check = new CheckBox { IsChecked = true, Tag = file.Path, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(check,file.Path);
            check.Click += (_,_) => Update();
            checks.Add(check);
            var word = status.Conflicts.Contains(file) ? "Xung đột" : StatusWord(file);
            var folder = Path.GetDirectoryName(file.Path);
            var caption = Ui.Stack(0,Ui.Text(Path.GetFileName(file.Path),14,true,wrap:false),
                string.IsNullOrEmpty(folder) ? null : Ui.Muted(folder,12,false));
            Button tile = null!;
            tile = Ui.ClickCard(Ui.Split(caption,Ui.Badge(word,word switch {
                "Mới"=>"ReadyBrush","Xoá" or "Xung đột"=>"DangerBrush",_=>"WarningBrush"})),
                file.Path,()=>SelectFile(file.Path,staged.Contains(file.Path) && !unstaged.Contains(file.Path),tile),padding:8);
            tile.ToolTip = file.Path;
            if (list.Children.Count == 0) tile.Loaded += (_,_) => { if (active == null) tile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            var row = Ui.Columns(8,(GridLength.Auto,check),(GitStar,tile));
            row.Margin = new(0,0,0,4);
            list.Children.Add(row);
        }
        Update();
        var left = Ui.Rows(8,(GridLength.Auto,Ui.Split(all,Ui.Badge($"{files.Length} file"))),
            (GitStar,Ui.Scroll(list)),(GridLength.Auto,Ui.Line()),(GridLength.Auto,message),(GridLength.Auto,save));
        return Ui.Columns(12,(new(324),Ui.Card(left,12)),(GitStar,Ui.Card(preview,12)));
    }

    record GitLine(string Text, char Marker);

    static List<GitLine> ParseGitLines(string diff)
    {

        var lines = new List<GitLine>();
        int old = 0, next = 0;
        foreach (var line in diff.Split('\n'))
        {
            var match = System.Text.RegularExpressions.Regex.Match(line,@"^@@ -(\d+)(?:,\d+)? \+(\d+)");
            if (match.Success)
            {
                old = int.Parse(match.Groups[1].Value);
                next = int.Parse(match.Groups[2].Value);
            }
            if (line.Length == 0) continue;
            if (old + next == 0 && !line.StartsWith("Binary")) continue;
            string before = "", after = "";
            if (line.StartsWith(' ') || line.StartsWith('-')) before = (old++).ToString();
            if (line.StartsWith(' ') || line.StartsWith('+')) after = (next++).ToString();
            lines.Add(new($"{before,6} {after,6}  {line}",line[0]));
        }
        return lines;
    }

    sealed class GitLineList : ListBox
    {
        // Bỏ lề của dòng danh sách thường để các dòng code sát nhau.
        static readonly ControlTemplate RowTemplate = new(typeof(ListBoxItem)) { VisualTree = new(typeof(ContentPresenter)) };

        public GitLineList()
        {
            BorderThickness = new(0);
            FontFamily = new("Consolas");
            FontSize = 14;
            ScrollViewer.SetHorizontalScrollBarVisibility(this,ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(this,ScrollBarVisibility.Auto);
            SetResourceReference(BackgroundProperty,"SurfaceBrush");
            SetResourceReference(ForegroundProperty,"TextBrush");
        }

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element,item);
            var row = (ListBoxItem)element;
            row.Template = RowTemplate;
            var line = new TextBlock { Text = ((GitLine)item).Text, Padding = new(8,2,8,2), FontFamily = new("Consolas"), FontSize = 14 };
            row.Content = line;
            line.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            line.SetResourceReference(TextBlock.BackgroundProperty,((GitLine)item).Marker switch
            {
                '+' => "AddedBackground", '-' => "RemovedBackground", '@' => "RaisedBrush", _ => "SurfaceBrush"
            });
        }
    }


    static void OpenGitLink(string link)
    {
        if (!Uri.TryCreate(link,UriKind.Absolute,out var uri) || uri.Scheme != "https")
            throw new IOException("Địa chỉ GitHub không hợp lệ.");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});
    }

    async Task<UIElement> GitHubPanel(Grid host,string path,string? branch,string? origin)
    {
        var gh = new GitHubService(path);
        try { Result(await Task.Run(()=>gh.GetStatusAsync())); }
        catch (Exception error)
        {
            return Ui.Scroll(Ui.Empty("icon_gear.png","Chưa kết nối GitHub",
                error.Message+"\nCài GitHub CLI bằng winget install --id GitHub.cli rồi chạy gh auth login trong Terminal.",
                Ui.Button("Thử lại",RenderPage)));
        }
        if (!host.IsVisible) return new Grid();
        void Publish()
        {
            var repo = Ui.Input("chủ-sở-hữu/tên-kho");
            var publish = new CheckBox { Content = "Công khai" };
            Ui.Dialog(this,"Tạo kho GitHub",Ui.Stack(12,Ui.Field("Chủ sở hữu/tên kho",repo),publish),"Tạo kho",() =>
            {
                var name = repo.Text.Trim();
                var hidden = publish.IsChecked != true;
                if (name.Split('/').Length != 2) return Task.FromResult<string?>("Cần ghi rõ chủ sở hữu/tên kho.");
                if (!Confirm($"Tạo kho {(hidden ? "riêng tư" : "công khai")} github.com/{name} và thêm origin cho {path}?\nNhánh {branch} chưa được đẩy."))
                    return Task.FromResult<string?>("Chưa tạo kho.");
                ChangeAsync(async () =>
                {
                    var result = Result(await Task.Run(()=>gh.CreateRepositoryAsync(name,hidden)));
                    if (IsVisible && GitNav.IsChecked == true && Current == path) MessageBox.Show(this,result);
                });
                return Task.FromResult<string?>(null);
            });
        }
        if (origin == null)
        {
            var create = Ui.Primary("Tạo kho mới…",Publish);
            create.IsEnabled = Idle;
            return Ui.Empty("icon_branch.png","Chưa có kho từ xa","Tạo kho riêng tư hoặc kết nối kho có sẵn ở phía trên.",create);
        }
        var target = Result(await Task.Run(()=>gh.RepositoryAsync()));
        if (!host.IsVisible) return new Grid();
        void NewPull()
        {
            var title = Ui.Input("Tiêu đề");
            var body = Ui.Input("Mô tả",multiline:true);
            var destination = Ui.Input("Nhánh đích","main");
            Ui.Dialog(this,"Tạo PR",Ui.Stack(12,Ui.Field("Tiêu đề",title),Ui.Field("Mô tả",body),Ui.Field("Nhánh đích",destination)),"Tạo PR",() =>
            {
                string basis = destination.Text.Trim(), subject = title.Text.Trim(), details = body.Text;
                if (branch == null || basis == "" || subject == "") return Task.FromResult<string?>("Hãy chọn nhánh, nhập tiêu đề và nhánh đích.");
                if (!Confirm($"Tạo PR “{subject}” tại {target.Url} ({target.Visibility})?\n{branch} → {basis}\norigin: {origin}"))
                    return Task.FromResult<string?>("Chưa tạo PR.");
                ChangeAsync(async () =>
                {
                    var result = Result(await Task.Run(()=>gh.CreatePullRequestAsync(subject,details,branch,basis,repository:target.Url)));
                    if (IsVisible && GitNav.IsChecked == true && Current == path) MessageBox.Show(this,result);
                });
                return Task.FromResult<string?>(null);
            });
        }
        var add = Ui.Primary("Tạo PR…",NewPull);
        add.IsEnabled = Idle && branch != null;
        var repoCard = Ui.ClickCard(Ui.Stack(4,Ui.Text(target.Url,16,true,wrap:false),Ui.Muted(target.Visibility)),target.Url,()=>OpenGitLink(target.Url));
        var pulls = await Task.Run(()=>gh.ListPullRequestsAsync());
        if (!host.IsVisible) return new Grid();
        var issues = await Task.Run(()=>gh.ListIssuesAsync());
        if (!host.IsVisible) return new Grid();
        StackPanel Entries(IEnumerable<(int Number,string Title,string State,string Url)> rows,string hint)
        {
            var list = new StackPanel();
            foreach (var entry in rows)
                list.Children.Add(Ui.ClickCard(Ui.Split(Ui.Text($"#{entry.Number}   {entry.Title}"),Ui.Badge(entry.State)),entry.Title,()=>OpenGitLink(entry.Url),padding:12));
            if (list.Children.Count == 0) list.Children.Add(Ui.Muted(hint));
            return list;
        }
        return Ui.Scroll(Ui.Stack(12,Ui.Split(repoCard,add),
            Ui.Card("Pull request",Entries((pulls.Value ?? []).Select(x=>(x.Number,x.Title,x.State,x.Url)),pulls.Value == null ? pulls.Message : "Chưa có PR.")),
            Ui.Card("Issue",Entries((issues.Value ?? []).Select(x=>(x.Number,x.Title,x.State,x.Url)),issues.Value == null ? issues.Message : "Chưa có issue."))));
    }

    static T Result<T>(GitHubResult<T> response)
    {
        if (response.State != GitHubState.Ready) throw new InvalidOperationException(response.Message);
        return response.Value!;
    }

}
