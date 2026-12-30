using System.Text;
using System.Text.Json.Serialization;

namespace AiTeam.Core;

/// <summary>Chỗ các agent làm việc: bản sao git worktree riêng, hoặc chính thư mục project nếu không có git.</summary>
public partial class Workspace : IDisposable
{
    public required string ProjectDir { get; init; }
    public required string WorkDir { get; init; }
    public bool Isolated { get; init; }
    public string? RepoRoot { get; init; }
    public string? WorktreeRoot { get; init; }
    /// <summary>Ảnh chụp project lúc bắt đầu, gồm cả phần chưa commit. Mọi thay đổi của nhóm được tính từ đây.</summary>
    public string? BaseCommit { get; set; }
    /// <summary>File đang chờ nhóm hợp nhất sau khi đưa bản mới của project vào bản sao.</summary>
    public IReadOnlyList<string> Unresolved { get; set; } = [];
    /// <summary>File không ghép được ở lần gộp gần nhất.</summary>
    [JsonIgnore] public IReadOnlyList<string> Conflicts { get; private set; } = [];
    /// <summary>File mới quá lớn nên không đưa vào bản sao.</summary>
    [JsonIgnore] public IReadOnlyList<string> Skipped { get; private set; } = [];
    [JsonIgnore] public string Request { get; internal set; } = "";

    static readonly Dictionary<string, string> GitEnvironment = new()
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "Never"
    };

    /// <summary>Chạy Git và trả về mã thoát cùng đầu ra của lệnh.</summary>
    public static Task<(int Code, string Out, string Err)> GitAsync(string dir, string? stdin, params string[] args) =>
        RunGitAsync(dir, stdin, args, CancellationToken.None);

    internal static Task<(int Code, string Out, string Err)> RunGitAsync(string dir, string? stdin,
        string[] args, CancellationToken ct, TimeSpan? timeout = null, string? index = null) =>
        CliProcess.RunAsync("git", dir,
            ["-c", "core.longpaths=true", "-c", "core.quotepath=false", "-c", "protocol.ext.allow=never", .. args],
            stdin, ct, timeout, index == null ? GitEnvironment : new Dictionary<string, string>(GitEnvironment) { ["GIT_INDEX_FILE"] = index });

    static Task<string> MustAsync(string dir, params string[] args) => IndexAsync(dir, null, null, args);

    // index: dùng một index tạm để không đụng tới phần người dùng đang stage.
    static async Task<string> IndexAsync(string dir, string? index, string? stdin, params string[] args)
    {
        var r = await RunGitAsync(dir, stdin, args, CancellationToken.None, null, index);
        if (r.Code != 0) throw new InvalidOperationException($"git {args[0]} lỗi: {r.Err.Trim()}");
        return r.Out;
    }

    /// <summary>Danh sách file (đường dẫn tương đối), bỏ file bị .gitignore và thư mục sinh tự động, có giới hạn độ dài.</summary>
    public static async Task<string> ListFilesAsync(string dir, int maxChars = 30000)
    {
        IEnumerable<string> files = [];
        var fromGit = false;
        try
        {
            var r = await GitAsync(dir, null, "ls-files", "--cached", "--others", "--exclude-standard");
            fromGit = r.Code == 0;
            if (fromGit) files = r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct();
        }
        catch (System.ComponentModel.Win32Exception) { /* máy không có git */ }
        if (!fromGit) files = Walk(dir, dir);

        var sb = new StringBuilder();
        foreach (var f in files)
        {
            if (sb.Length + f.Length > maxChars) { sb.AppendLine("(còn nữa, danh sách bị cắt vì quá dài)"); break; }
            sb.AppendLine(f);
        }
        return sb.Length == 0 ? "(chưa có file nào)" : sb.ToString().TrimEnd();
    }

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
        { ".git", ".vs", ".idea", "node_modules", "bin", "obj", "build", "dist", "__pycache__", ".venv", "venv", ".pio", "target" };

    static IEnumerable<string> Walk(string root, string dir)
    {
        var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        foreach (var f in Directory.EnumerateFiles(dir, "*", opt)) yield return Path.GetRelativePath(root, f).Replace('\\', '/');
        foreach (var d in Directory.EnumerateDirectories(dir, "*", opt))
            if (!SkipDirs.Contains(Path.GetFileName(d)))
                foreach (var f in Walk(root, d)) yield return f;
    }

    /// <summary>true nếu thư mục nằm trong repo git đã có ít nhất một commit.</summary>
    public static async Task<bool> CanIsolateAsync(string projectDir)
    {
        try { return (await GitAsync(projectDir, null, "rev-parse", "--verify", "HEAD")).Code == 0; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public static async Task<bool> HasLocalChangesAsync(string projectDir) =>
        (await MustAsync(projectDir, "status", "--porcelain")).Trim().Length > 0;

    public static Workspace Direct(string projectDir) => new() { ProjectDir = projectDir, WorkDir = projectDir };

    const long MaxUntracked = 50_000_000;

    /// <summary>
    /// Ghi trạng thái hiện tại của project thành một commit không thuộc nhánh nào.
    /// Không đổi file, index hay nhánh của người dùng. Trả về HEAD nếu không có gì chưa commit.
    /// </summary>
    static async Task<(string Commit, List<string> Skipped)> SnapshotAsync(string root)
    {
        if ((await MustAsync(root, "ls-files", "--unmerged")).Length > 0)
            throw new InvalidOperationException("Project đang có xung đột Git chưa xử lý xong. Hãy xử lý trước.");
        var head = (await MustAsync(root, "rev-parse", "HEAD")).Trim();
        var real = Path.GetFullPath(Path.Combine(root, (await MustAsync(root, "rev-parse", "--git-path", "index")).TrimEnd('\r', '\n')));
        var temp = Path.Combine(Path.GetTempPath(), $"aiteam-{Guid.NewGuid():N}.index");
        var skipped = new List<string>();
        try
        {
            // Chép index thật để Git khỏi phải băm lại những file không đổi.
            if (File.Exists(real)) File.Copy(real, temp);
            await IndexAsync(root, temp, null, "add", "-u");
            var files = new List<string>();
            foreach (var f in (await IndexAsync(root, temp, null, "ls-files", "--others", "--exclude-standard", "-z")).Split('\0'))
            {
                if (f.Length == 0 || f.EndsWith('/')) continue; // repo con nằm bên trong
                var info = new FileInfo(Path.Combine(root, f));
                if (info.Exists && info.Length > MaxUntracked) skipped.Add(f);
                else files.Add(f);
            }
            if (files.Count > 0)
                await IndexAsync(root, temp, string.Join('\0', files) + '\0',
                    "--literal-pathspecs", "add", "--pathspec-from-file=-", "--pathspec-file-nul");
            var tree = (await IndexAsync(root, temp, null, "write-tree")).Trim();
            var clean = tree == (await MustAsync(root, "rev-parse", "HEAD^{tree}")).Trim();
            return (clean ? head : await CommitTreeAsync(root, tree, head, "AI Team: trạng thái project lúc bắt đầu"), skipped);
        }
        finally { File.Delete(temp); File.Delete(temp + ".lock"); }
    }

    // Danh tính cố định: máy chưa cấu hình user.name vẫn chạy được, và commit này không bao giờ vào nhánh.
    static async Task<string> CommitTreeAsync(string root, string tree, string parent, string message) =>
        (await MustAsync(root, "-c", "user.name=AI Team", "-c", "user.email=ai-team@localhost", "-c", "commit.gpgSign=false",
            "commit-tree", tree, "-p", parent, "-m", message)).Trim();

    public static async Task<Workspace> CreateIsolatedAsync(string projectDir, string storage, string request = "")
    {
        var root = Path.GetFullPath((await MustAsync(projectDir, "rev-parse", "--show-toplevel")).Trim());
        var prefix = (await MustAsync(projectDir, "rev-parse", "--show-prefix")).TrimEnd('\r', '\n');
        storage = Directory.CreateDirectory(storage).FullName;
        if ((File.GetAttributes(storage) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Thư mục bản sao không được là liên kết.");
        var (start, skipped) = await SnapshotAsync(root);
        var tree = Path.Combine(storage, $"{Path.GetFileName(root)}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}");
        await MustAsync(root, "worktree", "add", "--detach", "--", tree, start);
        var work = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(tree, prefix)));
        Directory.CreateDirectory(work);
        var ws = new Workspace
        {
            ProjectDir = Path.GetFullPath(projectDir), WorkDir = work, Isolated = true,
            RepoRoot = root, WorktreeRoot = tree, BaseCommit = start, Skipped = skipped, Request = request
        };
        ws.Acquire();
        try { ws.SaveMetadata(); return ws; }
        catch { ws.Dispose(); throw; }
    }

    void SaveMetadata() => AtomicJson.Write(WorktreeRoot + ".json", new WorkspaceMetadata(this, Request));

    static string Literal(string path) => ":(top,literal)" + path;
    static readonly string[] DiffArgs = ["diff", "--cached", "--no-renames", "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/"];

    /// <summary>Mọi thay đổi so với lúc bắt đầu, gồm cả file mới, xoá, và cả khi agent tự commit.</summary>
    public async Task<string> DiffAsync(string? file = null)
    {
        if (!Isolated) return "";
        // Có thể có người đang mở bàn mới từ bản chung, Git không cho hai lệnh cùng ghi index.
        return await SharedAsync(async () =>
        {
            await MustAsync(WorktreeRoot!, "add", "-A");
            return await PreviewAsync(file);
        });
    }

    // Dùng index đã lấy từ ChangesAsync để chuyển file mà không tranh khoá git add.
    public Task<string> PreviewAsync(string? file)
    {
        EnsureLocked();
        return MustAsync(WorktreeRoot!, [.. DiffArgs, "--binary", BaseCommit!, "--",
            .. (file == null ? Array.Empty<string>() : new[] { Literal(file) })]);
    }

    public async Task<List<FileChange>> ChangesAsync()
    {
        if (!Isolated) return [];
        await SharedAsync(() => MustAsync(WorktreeRoot!, "add", "-A"));
        var status = (await MustAsync(WorktreeRoot!, [.. DiffArgs, "--name-status", "-z", BaseCommit!, "--"])).Split('\0');
        var stats = (await MustAsync(WorktreeRoot!, [.. DiffArgs, "--numstat", "-z", BaseCommit!, "--"])).Split('\0');
        var result = new List<FileChange>();
        for (int i = 0; i < stats.Length - 1; i++)
        {
            var fields = stats[i].Split('\t', 3);
            if (status[2 * i + 1] != fields[2]) throw new InvalidOperationException("Danh sách file đã thay đổi.");
            bool binary = fields[0] == "-";
            var kind = status[2 * i] switch { "A" => ChangeKind.Added, "D" => ChangeKind.Deleted, _ => ChangeKind.Modified };
            result.Add(new(fields[2], kind, binary ? 0 : int.Parse(fields[0]), binary ? 0 : int.Parse(fields[1]), binary));
        }
        return result;
    }

    /// <summary>Thay mỗi bản vá nhị phân bằng một dòng để gửi AI. Khi gộp phải dùng DiffAsync đầy đủ.</summary>
    public static string SummarizeBinaryDiff(string diff)
    {
        const string header = "diff --git ";
        if (!diff.Contains("\nGIT binary patch")) return diff;
        var result = new StringBuilder();
        var start = diff.StartsWith(header, StringComparison.Ordinal) ? 0 : diff.IndexOf("\n" + header, StringComparison.Ordinal) + 1;
        if (start == 0 && !diff.StartsWith(header, StringComparison.Ordinal)) return diff;
        result.Append(diff, 0, start);
        while (start < diff.Length)
        {
            int next = diff.IndexOf("\n" + header, start, StringComparison.Ordinal);
            int end = next < 0 ? diff.Length : next + 1;
            var block = diff.AsSpan(start, end - start);
            if (block.Contains("\nGIT binary patch\n", StringComparison.Ordinal)
                || block.Contains("\nGIT binary patch\r\n", StringComparison.Ordinal))
            {
                var names = block[header.Length..block.IndexOf('\n')].TrimEnd('\r');
                // Giữ cả hai đường dẫn nếu đổi tên. Tên chứa khoảng trắng có thể chứa cả " b/".
                int middle = names.Length / 2;
                if (names.StartsWith("a/") && names[middle..].StartsWith(" b/")
                    && names[2..middle].SequenceEqual(names[(middle + 3)..]))
                    names = names[2..middle];
                result.Append("[Tệp nhị phân] ").Append(names).Append('\n');
            }
            else result.Append(block);
            start = end;
        }
        return result.ToString();
    }

    // Ghép phần của nhóm (tính từ BaseCommit) với project ở trạng thái hiện tại. Chỉ tạo object, chưa ghi file nào.
    async Task<(string Ours, string Merged, List<string> Conflicts)> MergeAsync(string teamTree)
    {
        var (ours, _) = await SnapshotAsync(RepoRoot!);
        var team = await CommitTreeAsync(RepoRoot!, teamTree, BaseCommit!, "AI Team: thay đổi của nhóm");
        var (merged, conflicts) = await MergeTreesAsync(BaseCommit!, ours, team);
        return (ours, merged, conflicts);
    }

    async Task<(string Merged, List<string> Conflicts)> MergeTreesAsync(string from, string ours, string theirs)
    {
        var r = await GitAsync(RepoRoot!, null, "merge-tree", "--write-tree", "--name-only", "--no-messages", "-z",
            "--merge-base=" + from, ours, theirs);
        if (r.Code is not (0 or 1)) throw new InvalidOperationException("git merge-tree lỗi: " + r.Err.Trim());
        var parts = r.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return (parts[0], parts.Skip(1).Distinct().ToList());
    }

    // Cây gồm bản gốc cộng các file được chọn.
    async Task<string> SelectTreeAsync(HashSet<string> selected)
    {
        var entries = (await MustAsync(WorktreeRoot!, "ls-files", "--stage", "-z")).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split('\t', 2)).ToDictionary(e => e[1], e => e[0], StringComparer.Ordinal);
        var temp = Path.Combine(Path.GetTempPath(), $"aiteam-{Guid.NewGuid():N}.index");
        try
        {
            await IndexAsync(WorktreeRoot!, temp, null, "read-tree", BaseCommit!);
            var zero = new string('0', BaseCommit!.Length);
            // Xoá trước, thêm sau: một file có thể đã đổi thành thư mục cùng tên.
            var lines = selected.OrderBy(entries.ContainsKey).Select(f => $"{entries.GetValueOrDefault(f, $"0 {zero}")}\t{f}\0");
            await IndexAsync(WorktreeRoot!, temp, string.Concat(lines), "update-index", "-z", "--index-info");
            return (await IndexAsync(WorktreeRoot!, temp, null, "write-tree")).Trim();
        }
        finally { File.Delete(temp); File.Delete(temp + ".lock"); }
    }

    /// <summary>File vẫn còn dấu &lt;&lt;&lt;&lt;&lt;&lt;&lt; sau khi nhóm hợp nhất.</summary>
    List<string> Marked(HashSet<string>? selected) => Unresolved.Where(f => selected == null || selected.Contains(f)).Where(f =>
    {
        var path = Path.Combine(WorktreeRoot!, f);
        return File.Exists(path) && File.ReadLines(path).Any(l => l.StartsWith("<<<<<<< ") || l.StartsWith(">>>>>>> "));
    }).ToList();

    /// <summary>
    /// Đưa thay đổi vào project thật, không commit. Project có đổi trong lúc nhóm làm thì ghép ba chiều.
    /// Trả về lỗi, hoặc null nếu xong. Có lỗi thì project giữ nguyên; Conflicts cho biết file nào không ghép được.
    /// </summary>
    public async Task<string?> ApplyAsync(IEnumerable<string>? files = null)
    {
        Conflicts = [];
        if (!Isolated) return "Không có bản sao.";
        EnsureLocked();
        var selected = files?.ToHashSet(StringComparer.Ordinal);
        if (selected is { Count: 0 }) return "Hãy chọn ít nhất một file.";
        var changes = await ChangesAsync();
        if (changes.Count == 0) return "Không có thay đổi nào để gộp.";
        if (selected != null && !selected.IsSubsetOf(changes.Select(c => c.Path))) return "Có file không còn trong danh sách thay đổi.";
        if (Marked(selected) is { Count: > 0 } marked) return "Còn dấu xung đột chưa xử lý trong:\n" + string.Join('\n', marked);

        var team = selected == null || selected.Count == changes.Count
            ? (await MustAsync(WorktreeRoot!, "write-tree")).Trim() : await SelectTreeAsync(selected);
        var (ours, merged, conflicts) = await MergeAsync(team);
        if (conflicts.Count > 0)
        {
            Conflicts = conflicts;
            return "Project đã thay đổi ở cùng chỗ với nhóm trong:\n" + string.Join('\n', conflicts);
        }
        var patch = Path.GetTempFileName();
        try
        {
            // Git tự ghi patch nên file mã hoá lạ hay nhị phân vẫn nguyên byte.
            await MustAsync(RepoRoot!, "diff-tree", "-r", "-p", "--binary", "--full-index", "--no-renames", "--no-ext-diff", "--no-textconv",
                "--output=" + patch, ours, merged);
            if (new FileInfo(patch).Length == 0) return "Project đã có sẵn các thay đổi này, không còn gì để gộp.";
            // Kiểm tra trước để không bao giờ gộp dở dang.
            foreach (var check in new[] { true, false })
            {
                var r = await GitAsync(RepoRoot!, null, ["apply", .. (check ? new[] { "--check" } : []), "--whitespace=nowarn", patch]);
                if (r.Code != 0) return r.Err.Trim();
            }
            return null;
        }
        finally { File.Delete(patch); }
    }

    /// <summary>
    /// Đưa trạng thái mới nhất của project vào bản sao. Chỗ không tự ghép được có dấu xung đột để nhóm xử lý.
    /// Project không đổi. Trả về các file cần hợp nhất.
    /// </summary>
    public async Task<IReadOnlyList<string>> SyncAsync()
    {
        EnsureLocked();
        if (Marked(null) is { Count: > 0 }) return Unresolved;
        await MustAsync(WorktreeRoot!, "add", "-A");
        var (ours, merged, conflicts) = await MergeAsync((await MustAsync(WorktreeRoot!, "write-tree")).Trim());
        await MustAsync(WorktreeRoot!, "read-tree", "--reset", "-u", merged);
        await MustAsync(WorktreeRoot!, "update-ref", "--no-deref", "HEAD", ours);
        BaseCommit = ours;
        Unresolved = conflicts;
        SaveMetadata();
        return conflicts;
    }

    public static string MergePrompt(IEnumerable<string> files, string request) => $"""
        Trong lúc nhóm làm, project đã có thay đổi khác. Bản sao này đã được ghép với bản mới nhất của project, nhưng các file sau chưa ghép được:
        {string.Join('\n', files)}

        Hợp nhất từng file: giữ ý định của cả hai phía, bỏ phần làm trùng nhau, xoá hết dấu <<<<<<<, =======, >>>>>>>.
        Phía trên dấu ======= là project hiện tại, phía dưới là phần nhóm đã làm. File bị một bên xoá, một bên sửa thì tự quyết định theo mục đích chung.
        Sau đó kiểm tra những file khác có dùng tới phần vừa sửa, rồi build và chạy test nếu có.

        Yêu cầu ban đầu của phần nhóm đã làm:
        {request}
        """;

    public async Task RemoveAsync()
    {
        if (!Isolated) return;
        EnsureLocked();
        await CloseDesksAsync();
        await MustAsync(RepoRoot!, "worktree", "remove", "--force", "--", WorktreeRoot!);
        try { File.Delete(WorktreeRoot + ".json"); }
        finally { Dispose(); }
    }
}

public enum ChangeKind { Added, Modified, Deleted }
public record FileChange(string Path, ChangeKind Kind, int Added, int Removed, bool Binary);
