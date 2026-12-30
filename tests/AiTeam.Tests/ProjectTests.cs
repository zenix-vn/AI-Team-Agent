using System.Text.Json;
using AiTeam.Core;
using Xunit;

// Cô lập cấu hình Git của tiến trình test, kể cả khi máy chạy chưa có user.name/email.
[CollectionDefinition("Git offline", DisableParallelization = true)]
public class OfflineCollection;

[Collection("Git offline")]
public class ProjectTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("aiteam-test-").FullName;
    readonly Dictionary<string, string?> _previous = [];
    string Repo => Path.Combine(_root, "dự án");
    string StoreFile => Path.Combine(_root, "data", "projects.json");
    GitService Git => new(Repo);

    public ProjectTests()
    {
        var config = Path.Combine(_root, "test.gitconfig");
        File.WriteAllText(config, "[user]\n\tname = Kiểm thử\n\temail = test@example.invalid\n[core]\n\tautocrlf = false\n");
        Set("GIT_CONFIG_GLOBAL", config);
        Set("GIT_CONFIG_NOSYSTEM", "1");
        Set("GIT_ALLOW_PROTOCOL", "file");
        Set("GIT_CONFIG_COUNT", "0");
    }

    [Fact]
    public void HubImportRespectsRemovalAcrossRestarts()
    {
        var store = new ProjectStore(StoreFile);
        store.Import([]);
        Assert.Equal(1, new ProjectStore(StoreFile).Import([Repo]));
        store.Remove(store.Load().Single().Id);
        Assert.Equal(0, new ProjectStore(StoreFile).Import([Repo + Path.DirectorySeparatorChar]));
        store.Add(Repo);
        Assert.Empty(JsonSerializer.Deserialize<string[]>(File.ReadAllText(StoreFile + ".removed.json"))!);
        Assert.Single(new ProjectStore(StoreFile).Load());
    }

    [Fact]
    public async Task DesignImageRoundTrip()
    {
        await Init();
        var request = new Design(DesignKind.Image, "hoa", "1:1", "mực", "assets/design");
        Assert.Contains("image_generation", request.Prompt());
        Assert.Contains("assets/design", request.Prompt());
        Assert.Contains("Không ghi đè", request.Prompt());
        Assert.DoesNotContain("image_generation", (request with { Kind = DesignKind.Logo }).Prompt());
        using var ws = await Workspace.CreateIsolatedAsync(Repo, Path.Combine(_root, "wt"));
        try
        {
            var dir = Directory.CreateDirectory(request.DirectoryIn(ws.WorkDir));
            var file = Path.Combine(dir.FullName, "hoa.png");
            File.WriteAllText(file, "fake");
            Assert.False(request.Valid(file));
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            File.WriteAllBytes(file, png);
            Assert.True(request.Valid(Assert.Single(request.Files(ws.WorkDir))));
            var diff = await ws.DiffAsync();
            Assert.Contains("GIT binary patch", diff);
            Assert.DoesNotContain("GIT binary patch", Workspace.SummarizeBinaryDiff(diff));
            Assert.Null(await ws.ApplyAsync());
            Assert.Equal(png, File.ReadAllBytes(Assert.Single(request.Files(Repo))));
        }
        finally { await ws.RemoveAsync(); }
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("assets/../x")]
    [InlineData(@"C:\outside")]
    [InlineData("/outside")]
    [InlineData("assets/.git")]
    public void DesignRejectsUnsafeFolder(string path) =>
        Assert.Throws<IOException>(() => new Design(DesignKind.Logo, "", "", "", path).DirectoryIn(_root));
    void Set(string key, string value)
    {
        _previous[key] = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, value);
    }

    static async Task<string> G(string dir, params string[] args)
    {
        var result = await Workspace.GitAsync(dir, null, args);
        Assert.True(result.Code == 0, result.Err);
        return result.Out.TrimEnd('\r', '\n');
    }

    async Task Init()
    {
        Directory.CreateDirectory(Repo);
        await G(Repo, "init", "-b", "main");
        File.WriteAllText(Path.Combine(Repo, "cũ một.txt"), "gốc một\n");
        File.WriteAllText(Path.Combine(Repo, "hai.txt"), "gốc hai\n");
        await G(Repo, "add", "--", ".");
        await G(Repo, "commit", "-m", "ban đầu");
    }

    [Fact]
    public void Projects_normalize_import_edit_and_remove_only_metadata()
    {
        var store = new ProjectStore(StoreFile);
        Directory.CreateDirectory(Repo);
        File.WriteAllText(Path.Combine(Repo, "a"), "giữ lại");
        var p = store.Add(Repo + Path.DirectorySeparatorChar);
        Assert.Throws<InvalidOperationException>(() => store.Add(Path.Combine(Repo.ToUpperInvariant(), ".")));
        var q = Path.Combine(_root, "hai");
        Assert.Equal(1, store.Import([Repo, q, q, ""]));
        store.Update(p with { Name = "Một", Description = "thử", Pinned = true });
        Assert.Throws<InvalidOperationException>(() => store.Update(p with { Path = q }));
        var saved = new ProjectStore(StoreFile).Load();
        Assert.Equal("thử", saved.Single(x => x.Pinned).Description);
        Assert.True(store.Remove(p.Id));
        Assert.Single(store.Load());
        Assert.Equal("giữ lại", File.ReadAllText(Path.Combine(Repo, "a")));
    }

    [Theory]
    [InlineData("{oops")]
    [InlineData("[{}]")]
    [InlineData("null")]
    [InlineData("[null]")]
    public void Corrupt_store_is_backed_up_and_blocks_writes(string raw)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
        File.WriteAllText(StoreFile, raw);
        var store = new ProjectStore(StoreFile);
        Assert.Throws<InvalidDataException>(() => store.Load());
        Assert.Throws<InvalidDataException>(() => store.Add(Repo));
        Assert.Equal(raw, File.ReadAllText(StoreFile + ".bak"));
        Assert.Equal(raw, File.ReadAllText(StoreFile));
    }

    [Fact]
    public async Task Create_checks_identity_and_never_overwrites()
    {
        var store = new ProjectStore(StoreFile);
        File.WriteAllText(_root + "/test.gitconfig", "[user]\n name = T\n email =\n");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync(Repo));
        Assert.Contains("user.email", ex.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repo));
        File.WriteAllText(_root + "/test.gitconfig", "[user]\n name = T\n email = t@example.invalid\n");
        var project = await store.CreateAsync(Repo, "Ứng dụng", "Đọc trước");
        Assert.Equal(project, Assert.Single(store.Load()));
        Assert.Contains("Ứng dụng", File.ReadAllText(Path.Combine(Repo, "README.md")));
        Assert.True(File.Exists(Path.Combine(Repo, ".gitignore")));
        Assert.Single(await Git.HistoryAsync());
        Assert.Empty((await Git.StatusAsync()).Untracked);
        store.Remove(project.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync(Repo));
        Assert.Single(await Git.HistoryAsync());
    }

    [Fact]
    public async Task Selected_commit_preserves_unrelated_index_and_handles_literal_names()
    {
        await Init();
        File.WriteAllText(Path.Combine(Repo, "hai.txt"), "đã stage\n");
        await G(Repo, "add", "--", "hai.txt");
        File.WriteAllText(Path.Combine(Repo, "hai.txt"), "chưa stage\n");
        const string renamed = "tên mới có dấu.txt", added = "-bài [1].txt";
        await G(Repo, "mv", "--", "cũ một.txt", renamed);
        File.WriteAllText(Path.Combine(Repo, added), "dữ liệu mới\n");
        var status = await Git.StatusAsync();
        Assert.Equal("main", status.Branch);
        Assert.Equal("cũ một.txt", status.Staged.Single(x => x.Path == renamed).OriginalPath);
        Assert.Equal(added, Assert.Single(status.Untracked).Path);
        Assert.Contains("rename from cũ một.txt", await Git.DiffAsync(renamed, true));
        Assert.Contains("+dữ liệu mới", await Git.DiffAsync(added));
        Assert.Contains("+đã stage", await Git.DiffAsync("hai.txt", true));
        Assert.Contains("+chưa stage", await Git.DiffAsync("hai.txt"));
        await Git.CommitAsync("đổi tên", [renamed, added]);
        Assert.Equal("gốc hai", await G(Repo, "show", "HEAD:hai.txt"));
        Assert.Equal("đã stage", await G(Repo, "show", ":hai.txt"));
        Assert.Equal("dữ liệu mới", await G(Repo, "show", "HEAD:" + added));
        Assert.Equal("gốc một", await G(Repo, "show", "HEAD:" + renamed));
        var after = await Git.StatusAsync();
        Assert.Equal("hai.txt", Assert.Single(after.Staged).Path);
        Assert.Equal("hai.txt", Assert.Single(after.Unstaged).Path);
        Assert.Equal(["đổi tên", "ban đầu"], (await Git.HistoryAsync()).Select(c => c.Subject));
    }

    [Fact]
    public async Task Failed_commit_restores_untracked_files_and_keeps_existing_index()
    {
        await Init();
        await G(Repo, "config", "commit.gpgsign", "true");
        await G(Repo, "config", "gpg.program", Path.Combine(_root, "missing-signing-program.exe"));
        await G(Repo, "rm", "--cached", "--", "hai.txt");
        File.WriteAllText(Path.Combine(Repo, "mới.txt"), "chưa stage");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Git.CommitAsync("bị từ chối", ["mới.txt"]));
        var after = await Git.StatusAsync();
        Assert.Contains(after.Untracked, f => f.Path == "mới.txt");
        Assert.Equal("hai.txt", Assert.Single(after.Staged).Path);
        Assert.Single(await Git.HistoryAsync());
    }

    [Fact]
    public async Task Bad_names_urls_and_pathspecs_are_rejected()
    {
        await Init();
        foreach (var name in new[] { "--help", "x..y", "a b", "@{-1}", "a:bad" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Git.CreateBranchAsync(name));
            await Assert.ThrowsAsync<ArgumentException>(() => Git.SwitchBranchAsync(name));
        }
        foreach (var url in new[] { "--upload-pack=x", "ext::foo", "file:///local", "http://host/x",
            "https://", "git@-host:x", "ssh://-bad/repo", "https://a:b@host/repo", "git@host:x\n--foo" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Git.AddOriginAsync(url));
            await Assert.ThrowsAsync<ArgumentException>(() => new ProjectStore(StoreFile).CloneAsync(url, _root + "/bad"));
        }
        Assert.False(Directory.Exists(_root + "/bad"));
        Assert.Null(await Git.GetOriginAsync());
        foreach (var url in new[] { "git@host:team/repo.git", "ssh://git@host:2222/repo.git" })
        {
            await Git.AddOriginAsync(url);
            Assert.Equal(url, await Git.GetOriginAsync());
            await G(Repo, "remote", "remove", "origin");
        }
        await Assert.ThrowsAsync<ArgumentException>(() => Git.CommitAsync("x", ["."]));
        await Assert.ThrowsAsync<ArgumentException>(() => Git.CommitAsync("x", [":(glob)*"]));
        await Assert.ThrowsAsync<ArgumentException>(() => Git.DiffAsync("../ngoài.txt"));
        await Assert.ThrowsAsync<ArgumentException>(() => Git.CommitAsync("   ", ["hai.txt"]));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Git.FetchAsync(cts.Token));
    }

    [Fact]
    public async Task Bare_remote_upstream_fetch_ff_only_and_divergence()
    {
        await Init();
        var bare = Path.Combine(_root, "kho trống.git");
        await G(_root, "init", "--bare", "-b", "main", "--", bare);
        const string url = "https://offline.invalid/du-an.git";
        // Ánh xạ URL sang duy nhất helper nối trực tiếp với repo bare, không mở cổng mạng.
        Set("AITEAM_TEST_BARE", bare);
        Set("PATH", AppContext.BaseDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "aiteamtest");
        await G(_root, "config", "--global", "url.aiteamtest::local.insteadOf", url);
        await Git.AddOriginAsync(url);
        Assert.NotNull(await Git.GetOriginAsync());
        var destination = await Git.DestinationAsync();
        Assert.Equal("origin", destination.Remote);
        Assert.Equal("refs/heads/main", destination.Target);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Git.PushToAsync(destination with { Url = "changed" }));
        await Git.PushToAsync(destination);
        Assert.Equal("origin/main", (await Git.StatusAsync()).Upstream);
        var other = Path.Combine(_root, "bản sao");
        var project = await new ProjectStore(StoreFile).CloneAsync(url, other);
        var second = new GitService(project.Path);
        async Task Change(string dir, string name)
        {
            File.WriteAllText(Path.Combine(dir, name), "mới");
            await new GitService(dir).CommitAsync(name, [name]);
        }
        await Change(other, "đồng nghiệp");
        Assert.Equal(1, (await second.StatusAsync()).Ahead);
        await second.PushAsync();
        await Git.FetchAsync();
        Assert.Equal(1, (await Git.StatusAsync()).Behind);
        await Git.PullAsync();
        Assert.True(File.Exists(Path.Combine(Repo, "đồng nghiệp")));
        await Change(Repo, "tôi");
        await Change(other, "người khác");
        await second.PushAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Git.PullAsync());
        var status = await Git.StatusAsync();
        Assert.Equal((1, 1), (status.Ahead, status.Behind));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Git.PushAsync());
        Assert.Equal("người khác", (await second.HistoryAsync(1)).Single().Subject);
        await Assert.ThrowsAsync<TimeoutException>(() => new GitService(Repo, TimeSpan.FromMilliseconds(1)).FetchAsync());
    }

    [Fact]
    public async Task Branches_and_unmerged_files()
    {
        await Init();
        await Git.CreateBranchAsync("phụ");
        await Git.SwitchBranchAsync("phụ");
        File.WriteAllText(Path.Combine(Repo, "hai.txt"), "nhánh phụ\n");
        await Git.CommitAsync("sửa", ["hai.txt"]);
        await Git.SwitchBranchAsync("main");
        File.WriteAllText(Path.Combine(Repo, "hai.txt"), "nhánh chính\n");
        await Git.CommitAsync("sửa chính", ["hai.txt"]);
        Assert.Contains("phụ", await Git.BranchesAsync());
        Assert.NotEqual(0, (await Workspace.GitAsync(Repo, null, "merge", "phụ")).Code);
        Assert.Equal("hai.txt", Assert.Single((await Git.StatusAsync()).Conflicts).Path);
    }

    [Fact]
    public async Task Binary_patch_is_only_shortened_for_display()
    {
        await Init();
        string project = Directory.CreateDirectory(Path.Combine(Repo, "thư mục")).FullName;
        File.WriteAllText(Path.Combine(project, "dữ liệu"), "1");
        await Git.CommitAsync("thư mục", ["thư mục/dữ liệu"]);
        using var ws = await Workspace.CreateIsolatedAsync(project, Path.Combine(_root, "wt"));
        var bytes = new byte[80000];
        new Random(10).NextBytes(bytes);
        bytes[0] = 0;
        File.WriteAllBytes(Path.Combine(ws.WorkDir, "ảnh lớn.bin"), bytes);
        File.WriteAllText(Path.Combine(ws.WorkDir, "z.txt"), "sau ảnh");
        File.WriteAllText(Path.Combine(ws.WorkDir, "dữ liệu"), "trước ảnh");
        var diff = await ws.DiffAsync();
        Assert.Contains("GIT binary patch", diff);
        var shown = Workspace.SummarizeBinaryDiff(diff);
        Assert.DoesNotContain("GIT binary patch", shown);
        Assert.Contains("[Tệp nhị phân] thư mục/ảnh lớn.bin", shown);
        Assert.Contains("+trước ảnh", shown);
        Assert.Contains("+sau ảnh", shown);
        Assert.True(shown.Length < 1500);
        Assert.Null(await ws.ApplyAsync());
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(project, "ảnh lớn.bin")));
        await ws.RemoveAsync();
    }

    [Fact]
    public async Task GitHub_cli_json_and_creation_are_offline_and_private_by_default()
    {
        await Init();
        var gh = new GitHubService(Repo, executable: Path.Combine(AppContext.BaseDirectory, "git-remote-aiteamtest.exe"));
        Assert.Equal(GitHubState.Ready, (await gh.GetStatusAsync()).State);
        Assert.Equal("Lỗi", Assert.Single((await gh.ListIssuesAsync()).Value!).Title);
        Assert.True(Assert.Single((await gh.ListPullRequestsAsync()).Value!).IsDraft);
        Assert.Equal("https://offline.invalid/6", (await gh.CreatePullRequestAsync(
            "Tiêu đề có dấu", "Nội dung\nhai dòng", "fix", "main")).Value);
        Assert.Equal("https://offline.invalid/du-an", (await gh.CreateRepositoryAsync("team/du-an")).Value);
        await Assert.ThrowsAsync<ArgumentException>(() => gh.CreatePullRequestAsync("PR", "", "--bad", "main"));
    }

    [Fact]
    public async Task Missing_gh_has_a_clear_result()
    {
        var gh = new GitHubService(_root, executable: Path.Combine(_root, "missing-gh.exe"));
        var status = await gh.GetStatusAsync();
        Assert.Equal(GitHubState.Missing, status.State);
        Assert.Contains("GitHub CLI", status.Message);
        Assert.Equal(GitHubState.Missing, (await gh.ListIssuesAsync()).State);
        Assert.Equal(GitHubState.Missing, (await gh.ListPullRequestsAsync()).State);
        Assert.Equal(GitHubState.Missing, (await gh.CreateRepositoryAsync("repo")).State);
        Assert.Equal(GitHubState.Missing, (await gh.CreatePullRequestAsync("PR", "", "abc", "main")).State);
        await Assert.ThrowsAsync<ArgumentException>(() => gh.CreateRepositoryAsync("--help"));
    }

    public void Dispose()
    {
        foreach (var (key, value) in _previous) Environment.SetEnvironmentVariable(key, value);
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}
