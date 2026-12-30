using AiTeam.Core;
using AiTeam.Views;
using System.IO;
using System.Windows.Data;

namespace AiTeam;

public partial class MainWindow
{
    void SetupDesign()
    {
        Studio.Notice.SetBinding(System.Windows.Controls.TextBlock.TextProperty, new Binding("Text") { Source = StatusText });
        Studio.IsVisibleChanged += (_, _) => { if (Studio.IsVisible) RefreshDesign(); };
        Studio.Reload.Click += (_, _) => RefreshDesign();
        Studio.Folder.TextChanged += (_, _) => RefreshDesign();
        Studio.Stop.Click += Stop_Click;
        Studio.Merge.Click += (_, _) =>
        {
            WorkNav.IsChecked = true;
            Tabs.SelectedItem = DiffTab;
        };
        Studio.Reject.Click += Discard_Click;
        Studio.Create.Click += async (_, _) =>
        {
            var request = Studio.Request;
            try
            {
                if (request.Brief == "") throw new IOException("Hãy mô tả thiết kế.");
                var project = Current;
                Studio.Create.IsEnabled = Studio.Fields.IsEnabled = false;
                await Task.Run(() => request.DirectoryIn(project));
                if (!Studio.IsVisible || Current != project || !Idle) return;
                if (request.Kind == DesignKind.Image)
                {
                    var agent = _agents[AgentKind.Codex];
                    if (!agent.Ready) throw new IOException("Tạo ảnh cần Codex đã cài, đăng nhập và bật trong Cài đặt.");
                    Studio.Create.IsEnabled = false;
                    var result = await CliRunner.CaptureAsync(agent.Exe!, ["features", "list"], TimeSpan.FromSeconds(8));
                    if (!Studio.IsVisible || Current != project || !Idle) return;
                    if (result.Code != 0 || !System.Text.RegularExpressions.Regex.IsMatch(result.Out, @"(?m)^image_generation\s+\S+\s+true\s*$"))
                        throw new IOException("Codex chưa bật hoặc không xác minh được image_generation. Vẫn có thể tạo SVG và mockup.");
                }
                Studio.Create.IsEnabled = true;
                await RunTaskAsync(request.Prompt(), request);
            }
            catch (Exception ex) { StatusText.Text = ex.Message; }
            finally { UpdateControls(); }
        };
    }

    void RefreshDesign()
    {
        Studio.Stop.Visibility = _working ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        Studio.Create.Visibility = _working ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        Studio.Refresh(Current, _pending);
        Studio.Merge.IsEnabled = Studio.Reject.IsEnabled = Idle && _pending != null;
    }

    static async Task VerifyDesign(Design request, Workspace ws, HashSet<string> existing)
    {
        request.DirectoryIn(ws.ProjectDir);
        await ws.DiffAsync();
        var added = await Workspace.GitAsync(ws.WorkDir, null, "diff", "--cached", "--name-only",
            "--diff-filter=A", "-z", "--relative", ws.BaseCommit!, "--", ".");
        if (added.Code != 0) throw new IOException(added.Err);
        var staged = added.Out.Split('\0').ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in request.Files(ws.WorkDir))
        {
            var relative = Path.GetRelativePath(ws.WorkDir, file);
            if (existing.Contains(file) || !staged.Contains(relative.Replace('\\','/')) ||
                File.Exists(Path.Combine(ws.ProjectDir, relative)) || !request.Valid(file)) continue;
            if (request.Kind == DesignKind.Image) DesignView.Decode(file);
            return;
        }
        throw new IOException(request.Kind == DesignKind.Image
            ? "Không có ảnh PNG/JPG mới hợp lệ để gộp. Kiểm tra quyền tạo ảnh Codex và nhật ký ở Làm việc."
            : "Không có file mới đúng định dạng để gộp. Kiểm tra thư mục và .gitignore.");
    }
}
