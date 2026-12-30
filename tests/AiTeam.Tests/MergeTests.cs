using System.Diagnostics;
using AiTeam.Core;
using Xunit;

/// <summary>Bản sao bắt đầu từ trạng thái thật của project và ghép được khi project đổi giữa chừng.</summary>
[Collection("Git offline")]
public class MergeTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("aiteam-merge-").FullName;
    string Repo => Path.Combine(_root, "dự án");
    string Storage => Path.Combine(_root, "wt");
    const string Text = "một\nhai\nba\nbốn\nnăm\nsáu\nbảy\n";

    static async Task<string> G(string dir, params string[] a)
    {
        var r = await Workspace.GitAsync(dir, null, a);
        Assert.True(r.Code == 0, r.Err);
        return r.Out;
    }

    async Task Init(string crlf = "false")
    {
        Directory.CreateDirectory(Path.Combine(Repo, "sub"));
        await G(Repo, "init"); await G(Repo, "config", "core.autocrlf", crlf);
        await G(Repo, "config", "user.name", "t"); await G(Repo, "config", "user.email", "t@t");
        Write(Repo, "a.txt", Text); Write(Repo, "sub/b.txt", "b\n"); Write(Repo, ".gitignore", "*.env\n");
        await G(Repo, "add", "-A"); await G(Repo, "commit", "-m", "init");
    }

    static void Write(string dir, string file, string text) => File.WriteAllText(Path.Combine(dir, file), text);
    static string Read(string dir, string file) => File.ReadAllText(Path.Combine(dir, file)).Replace("\r\n", "\n");

    [Theory] [InlineData("true")] [InlineData("false")]
    public async Task Copy_sees_uncommitted_work_and_leaves_git_state_alone(string crlf)
    {
        await Init(crlf);
        Write(Repo, "a.txt", "đã stage\n"); await G(Repo, "add", "a.txt"); Write(Repo, "a.txt", "đang sửa\n");
        Write(Repo, "mới.txt", "chưa add\n"); Write(Repo, "bí mật.env", "x"); File.Delete(Path.Combine(Repo, "sub", "b.txt"));
        var before = await G(Repo, "status", "--porcelain") + await G(Repo, "diff", "--cached") + await G(Repo, "rev-parse", "HEAD");
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Storage);
        Assert.Equal("đang sửa\n", Read(ws.WorkDir, "a.txt"));
        Assert.Equal("chưa add\n", Read(ws.WorkDir, "mới.txt"));
        Assert.False(File.Exists(Path.Combine(ws.WorkDir, "bí mật.env")));
        Assert.False(File.Exists(Path.Combine(ws.WorkDir, "sub", "b.txt")));
        Assert.Empty(await ws.ChangesAsync()); // phần của người dùng không bị tính là của nhóm
        Assert.Equal(before, await G(Repo, "status", "--porcelain") + await G(Repo, "diff", "--cached") + await G(Repo, "rev-parse", "HEAD"));
        Assert.Equal("", await G(Repo, "log", "--branches", "--tags", "--grep=AI Team", "--format=%H"));
    }

    // Đúng tình huống đã gặp: gộp lượt 1 mà chưa commit, rồi chạy và gộp lượt 2.
    [Theory] [InlineData("true")] [InlineData("false")]
    public async Task Second_run_builds_on_first_without_commit(string crlf)
    {
        await Init(crlf);
        using (var one = await Workspace.CreateIsolatedAsync(Repo, Storage))
        {
            Write(one.WorkDir, "a.txt", Text.Replace("hai", "HAI")); Write(one.WorkDir, "mới.txt", "1\n");
            Assert.Null(await one.ApplyAsync());
            await one.RemoveAsync();
        }
        using var two = await Workspace.CreateIsolatedAsync(Repo, Storage);
        Assert.Contains("HAI", Read(two.WorkDir, "a.txt"));
        Write(two.WorkDir, "a.txt", Text.Replace("hai", "HAI HAI")); Write(two.WorkDir, "mới.txt", "1\n2\n");
        Assert.Null(await two.ApplyAsync());
        Assert.Contains("HAI HAI", Read(Repo, "a.txt"));
        Assert.Equal("1\n2\n", Read(Repo, "mới.txt"));
    }

    [Fact] public async Task Project_edits_elsewhere_in_same_file_are_kept()
    {
        await Init();
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Storage);
        Write(ws.WorkDir, "a.txt", Text.Replace("bảy", "BẢY")); Write(ws.WorkDir, "sub/b.txt", "nhóm\n");
        Write(Repo, "a.txt", Text.Replace("một", "MỘT"));
        await G(Repo, "commit", "-am", "tôi commit giữa chừng");
        Assert.Null(await ws.ApplyAsync(["a.txt"]));
        Assert.Equal(Text.Replace("bảy", "BẢY").Replace("một", "MỘT"), Read(Repo, "a.txt"));
        Assert.Equal("b\n", Read(Repo, "sub/b.txt"));
    }

    [Fact] public async Task Conflict_is_synced_resolved_and_applied()
    {
        await Init();
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Storage, "việc");
        Write(ws.WorkDir, "a.txt", Text.Replace("bốn", "nhóm")); Write(ws.WorkDir, "mới.txt", "nhóm\n");
        Write(Repo, "a.txt", Text.Replace("bốn", "tôi")); Write(Repo, "của tôi.txt", "tôi\n");
        Assert.Contains("a.txt", await ws.ApplyAsync());
        Assert.Equal(["a.txt"], ws.Conflicts);
        Assert.Equal(Text.Replace("bốn", "tôi"), Read(Repo, "a.txt"));
        Assert.False(File.Exists(Path.Combine(Repo, "mới.txt")));

        Assert.Equal(["a.txt"], await ws.SyncAsync());
        Assert.Contains("<<<<<<<", Read(ws.WorkDir, "a.txt"));
        Assert.Equal("tôi\n", Read(ws.WorkDir, "của tôi.txt"));
        Assert.Equal("nhóm\n", Read(ws.WorkDir, "mới.txt"));
        Assert.DoesNotContain("của tôi.txt", (await ws.ChangesAsync()).Select(c => c.Path));
        Assert.Contains("dấu xung đột", await ws.ApplyAsync());
        Assert.Equal(["a.txt"], await ws.SyncAsync()); // chưa xử lý xong thì không ghép chồng lần nữa

        ws.Dispose(); // tắt mở lại app vẫn nhớ còn xung đột
        using var again = (await Workspace.OpenAsync(Storage, ws.WorktreeRoot + ".json"))!.Workspace;
        Assert.Contains("dấu xung đột", await again.ApplyAsync());
        Write(again.WorkDir, "a.txt", Text.Replace("bốn", "tôi và nhóm"));
        Assert.Null(await again.ApplyAsync());
        Assert.Equal(Text.Replace("bốn", "tôi và nhóm"), Read(Repo, "a.txt"));
        Assert.Equal("nhóm\n", Read(Repo, "mới.txt"));
    }

    [Fact] public async Task Select_file_replaced_by_folder()
    {
        await Init();
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Storage);
        File.Delete(Path.Combine(ws.WorkDir, "a.txt")); Directory.CreateDirectory(Path.Combine(ws.WorkDir, "a.txt"));
        Write(ws.WorkDir, "a.txt/x", "x\n"); Write(ws.WorkDir, "khác.txt", "k\n");
        Assert.Null(await ws.ApplyAsync(["a.txt", "a.txt/x"]));
        Assert.Equal("x\n", Read(Repo, "a.txt/x"));
        Assert.False(File.Exists(Path.Combine(Repo, "khác.txt")));
    }

    [Theory] [InlineData("")] [InlineData("sub")]
    public async Task Junction_project_runs_reopens_and_applies(string inside)
    {
        await Init();
        var link = Path.Combine(_root, "liên kết");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.Combine(Repo, inside)}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
            await p.WaitForExitAsync();
        try
        {
            using var ws = await Workspace.CreateIsolatedAsync(link, Storage, "việc");
            Write(ws.WorkDir, "x.txt", "x\n");
            ws.Dispose();
            using var again = (await Workspace.OpenAsync(Storage, ws.WorktreeRoot + ".json"))!.Workspace;
            Assert.Null(await again.ApplyAsync());
            Assert.Equal("x\n", Read(link, "x.txt"));
        }
        finally { Directory.Delete(link); }
    }

    [Fact] public async Task Huge_new_file_stays_out_of_git()
    {
        await Init();
        using (var f = File.Create(Path.Combine(Repo, "phim.mp4"))) f.SetLength(50_000_001);
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Storage);
        Assert.Equal(["phim.mp4"], ws.Skipped);
        Assert.False(File.Exists(Path.Combine(ws.WorkDir, "phim.mp4")));
    }

    [Fact] public async Task Unfinished_git_merge_is_refused()
    {
        await Init();
        await G(Repo, "switch", "-c", "khác"); Write(Repo, "a.txt", "1\n"); await G(Repo, "commit", "-am", "1");
        await G(Repo, "switch", "-"); Write(Repo, "a.txt", "2\n"); await G(Repo, "commit", "-am", "2");
        await Workspace.GitAsync(Repo, null, "merge", "khác");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Workspace.CreateIsolatedAsync(Repo, Storage));
    }

    public void Dispose()
    {
        foreach (var f in new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories)) f.Attributes = FileAttributes.Normal;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }
}
