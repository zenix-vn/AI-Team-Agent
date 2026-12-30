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

    async void LoadGit(StackPanel panel, string path)
    {
        // Mỗi lần tải sở hữu một cây điều khiển riêng. Khi đổi dự án cây cũ bị tháo khỏi view.
        var info = Card(panel, Path.GetFileName(path));
        info.Children.Add(Detail(path));
        var line = Note("Đang đọc kho Git…");
        info.Children.Add(line);
        try
        {
            var git = new GitService(path);
            var probe = await Task.Run(() => Workspace.GitAsync(path,null,"rev-parse","--show-toplevel"));
            if (probe.Code != 0)
            {
                line.Text = "Chưa đọc được kho Git. " + probe.Err;
                info.Children.Add(ActionButton("Khởi tạo Git", () => ChangeAsync(async () =>
                {
                    var result = await Task.Run(() => Workspace.GitAsync(path,null,"init","--initial-branch=main","--","."));
                    if (result.Code != 0) throw new InvalidOperationException("Không khởi tạo được Git. " + result.Err);
                })));
                return;
            }
            var status = await Task.Run(() => git.StatusAsync());
            line.Text = BranchLabel(status);
            if (!panel.IsVisible) return;
            if (_working) info.Children.Add(Note("Nhóm đang làm việc. Các thao tác ghi đã khoá."));
            var origin = await Task.Run(() => git.GetOriginAsync());
            if (origin != null) info.Children.Add(Detail("origin   ·   " + origin));
            if (origin == null)
            {
                var remote = Field(info,"Chưa có remote. Dán URL để thêm origin, hoặc tạo kho mới ở tab GitHub.");
                info.Children.Add(Row(ActionButton("Thêm origin", () => ChangeAsync(() => git.AddOriginAsync(remote.Text.Trim())))));
            }
            else info.Children.Add(Row(ActionButton("Fetch", () => ChangeAsync(() => git.FetchAsync())),
                ActionButton("Pull", () => ChangeAsync(() => git.PullAsync())),
                ActionButton("Push…", () => ChangeAsync(async () =>
                {
                    var dest = await git.DestinationAsync();
                    if (Confirm($"Đẩy {dest.Local} tới {dest.Remote} → {dest.Target}?\n{dest.Url}\nQuyền xem theo kho đích."))
                        await git.PushToAsync(dest);
                }))));
            var tabs = new TabControl();
            panel.Children.Add(tabs);
            StackPanel Section(string name)
            {
                var body = new StackPanel { Margin = new(8) };
                tabs.Items.Add(new TabItem { Header = name, Content = body });
                return body;
            }
            Files(Section("Thay đổi"),git,status);
            var branches = Section("Nhánh");
            var commits = Section("Commit");
            var hub = Section("GitHub");
            hub.Children.Add(ActionButton("Tải GitHub", () => LoadHub(hub,path,status.Branch,origin)));
            var branch = Field(branches,"Tên nhánh mới");
            branches.Children.Add(Row(ActionButton("Tạo nhánh", () => ChangeAsync(() => git.CreateBranchAsync(branch.Text.Trim())))));
            foreach (var b in await Task.Run(() => git.BranchesAsync()))
                branches.Children.Add(Row(ActionButton("Chuyển", () => ChangeAsync(() => git.SwitchBranchAsync(b))),Note(b)));
            if (branches.Children.Count == 3) branches.Children.Add(Note("Chưa có nhánh đã commit."));
            var history = await Task.Run(() => git.HistoryAsync());
            if (history.Count == 0) commits.Children.Add(Note("Chưa có commit."));
            foreach (var c in history)
                commits.Children.Add(Note($"{c.Hash[..8]}   ·   {c.Date.LocalDateTime:dd/MM/yyyy HH:mm}   ·   {c.Author}\n{c.Subject}"));
        }
        catch (Exception ex) { info.Children.Add(Note("Không tải được Git. " + ex.Message)); }
    }

    void Files(StackPanel panel, GitService git, GitStatus status)
    {
        var changes = status.Staged.Concat(status.Unstaged).Concat(status.Untracked).Concat(status.Conflicts).DistinctBy(f => f.Path);
        var choices = new List<CheckBox>();
        var preview = new TextBlock { FontFamily = new("Consolas"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) };
        var list = new StackPanel();
        int request = 0;
        async void ReadDiff(string file, bool staged)
        {
            int id = ++request;
            preview.Text = "Đang tải…";
            try
            {
                var diff = await Task.Run(() => git.DiffAsync(file,staged));
                if (id != request) return;
                preview.Text = "";
                if (diff == "") preview.Text = "Không có khác biệt.";
                foreach (var line in diff.Split('\n'))
                {
                    var run = new System.Windows.Documents.Run(line + "\n");
                    if (line.StartsWith('+') || line.StartsWith('-'))
                        run.SetResourceReference(TextBlock.BackgroundProperty, line[0] == '+' ? "AddedBackground" : "RemovedBackground");
                    preview.Inlines.Add(run);
                }
            }
            catch (Exception e) { if (id == request) preview.Text = "Không đọc được diff. " + e.Message; }
        }
        foreach (var f in changes)
        {
            var check = new CheckBox { Content = new TextBlock { Text = $"{StatusWord(f)}   {f.Path}" }, Tag = f.Path, IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(check, f.Path);
            choices.Add(check);
            var row = new DockPanel();
            void View(string title, bool staged)
            {
                var button = ActionButton(title, () => ReadDiff(f.Path, staged));
                button.Margin = new(6, 2, 6, 2);
                button.Padding = new(10, 3, 10, 3);
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
            var isStaged = status.Staged.Any(u => u.Path == f.Path);
            if (!isStaged || status.Unstaged.Any(u => u.Path == f.Path)) View("Xem", false);
            if (isStaged) View("Xem phần đã stage", true);
            row.Children.Add(check);
            list.Children.Add(row);
        }
        if (choices.Count == 0) { panel.Children.Add(Note("Không có thay đổi nào chưa commit.")); return; }
        var all = new CheckBox { Content = "Tất cả", IsChecked = true, FontWeight = FontWeights.SemiBold };
        all.Click += (_, _) => { foreach (var c in choices) c.IsChecked = all.IsChecked; };
        foreach (var c in choices) c.Click += (_, _) => all.IsChecked = choices.All(x => x.IsChecked == true);
        panel.Children.Add(all);
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var message = Field(panel,"Lời nhắn commit");
        panel.Children.Add(Row(ActionButton("Commit file đã chọn", () =>
        {
            var paths = choices.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
            var text = message.Text;
            ChangeAsync(() => git.CommitAsync(text,paths));
        }, "PrimaryButton")));
        panel.Children.Add(preview);
    }

    static T Result<T>(GitHubResult<T> response)
    {
        if (response.State != GitHubState.Ready) throw new InvalidOperationException(response.Message);
        return response.Value!;
    }

    async void LoadHub(StackPanel hub, string path, string? branch, string? origin)
    {
        hub.Children.Clear();
        var line = Note("Đang kết nối GitHub…");
        hub.Children.Add(line);
        try
        {
            var gh = new GitHubService(path);
            Result(await Task.Run(() => gh.GetStatusAsync()));
            if (origin == null)
            {
                line.Text = "Chưa có origin.";
                var repo = Field(hub,"Chủ sở hữu/tên kho");
                var publish = new CheckBox { Content = "Công khai" };
                hub.Children.Add(publish);
                hub.Children.Add(Row(ActionButton("Tạo kho…", () =>
                {
                    var name = repo.Text.Trim();
                    var hidden = publish.IsChecked != true;
                    if (name.Split('/').Length != 2) throw new ArgumentException("Cần ghi rõ chủ sở hữu/tên kho.");
                    if (Confirm($"Tạo kho {(hidden ? "riêng tư" : "công khai")} github.com/{name} và thêm origin cho {path}?\nNhánh {branch} chưa được đẩy."))
                        ChangeAsync(async () => MessageBox.Show(this,Result(await gh.CreateRepositoryAsync(name,hidden))));
                })));
                return;
            }
            var target = Result(await Task.Run(() => gh.RepositoryAsync()));
            line.Text = $"{target.Url}   ·   {target.Visibility}";
            var title = Field(hub,"Tiêu đề PR");
            var body = Field(hub,"Mô tả");
            var destination = Field(hub,"Nhánh đích","main");
            hub.Children.Add(Row(ActionButton("Tạo PR…", () =>
            {
                var basis = destination.Text.Trim();
                var subject = title.Text;
                var details = body.Text;
                if (branch == null) throw new InvalidOperationException("Hãy chuyển sang một nhánh.");
                if (Confirm($"Tạo PR “{subject}” tại {target.Url} ({target.Visibility})?\n{branch} → {basis}\norigin: {origin}"))
                    ChangeAsync(async () => MessageBox.Show(this,Result(await gh.CreatePullRequestAsync(subject,details,branch,basis,repository:target.Url))));
            })));
            var prs = Card(hub,"Pull request");
            var issues = Card(hub,"Issue");
            var pulls = await Task.Run(() => gh.ListPullRequestsAsync());
            foreach (var pr in pulls.Value ?? []) prs.Children.Add(Note($"#{pr.Number}   {pr.State}   {pr.Title}"));
            if (prs.Children.Count == 1) prs.Children.Add(Note(pulls.Value == null ? pulls.Message : "Chưa có PR."));
            var tickets = await Task.Run(() => gh.ListIssuesAsync());
            foreach (var issue in tickets.Value ?? []) issues.Children.Add(Note($"#{issue.Number}   {issue.State}   {issue.Title}"));
            if (issues.Children.Count == 1) issues.Children.Add(Note(tickets.Value == null ? tickets.Message : "Chưa có issue."));
        }
        catch (Exception e)
        {
            line.Text = "Không tải được GitHub. " + e.Message + "\nCài bằng winget install --id GitHub.cli rồi chạy gh auth login trong Terminal và tải lại.";
        }
    }
}
