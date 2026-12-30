using System.Diagnostics;
using System.Text;

namespace AiTeam.Core;

/// <summary>Chỗ các agent làm việc: bản sao git worktree riêng, hoặc chính thư mục project nếu không có git.</summary>
public class Workspace
{
    public required string ProjectDir { get; init; }
    public required string WorkDir { get; init; }
    public bool Isolated { get; init; }
    public string? RepoRoot { get; init; }
    public string? WorktreeRoot { get; init; }
    public string? BaseCommit { get; init; }

    static readonly UTF8Encoding Utf8 = new(false);

    public static async Task<(int Code, string Out, string Err)> GitAsync(string dir, string? stdin, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
        };
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.longpaths=true");
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=false");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Không chạy được git");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (stdin != null) await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();
        await p.WaitForExitAsync();
        return (p.ExitCode, await o, await e);
    }

    static async Task<string> MustAsync(string dir, params string[] args)
    {
        var r = await GitAsync(dir, null, args);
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

    public static async Task<Workspace> CreateIsolatedAsync(string projectDir, string storage)
    {
        var root = Path.GetFullPath((await MustAsync(projectDir, "rev-parse", "--show-toplevel")).Trim());
        var prefix = (await MustAsync(projectDir, "rev-parse", "--show-prefix")).Trim();
        var head = (await MustAsync(projectDir, "rev-parse", "HEAD")).Trim();
        Directory.CreateDirectory(storage);
        var tree = Path.Combine(storage, $"{Path.GetFileName(root)}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}");
        await MustAsync(root, "worktree", "add", "--detach", tree, head);
        var work = Path.GetFullPath(Path.Combine(tree, prefix));
        Directory.CreateDirectory(work);
        return new Workspace
        {
            ProjectDir = projectDir, WorkDir = work, Isolated = true,
            RepoRoot = root, WorktreeRoot = tree, BaseCommit = head
        };
    }

    /// <summary>Mọi thay đổi so với lúc bắt đầu, gồm cả file mới, xoá, và cả khi agent tự commit.</summary>
    public async Task<string> DiffAsync()
    {
        if (!Isolated) return "";
        await MustAsync(WorktreeRoot!, "add", "-A");
        return await MustAsync(WorktreeRoot!, "diff", "--cached", "--binary", BaseCommit!);
    }

    /// <summary>Đưa thay đổi vào project thật. Không commit. Trả về lỗi, hoặc null nếu xong.</summary>
    public async Task<string?> ApplyAsync()
    {
        var diff = await DiffAsync();
        if (diff.Length == 0) return "Không có thay đổi nào để gộp.";
        // Kiểm tra trước để không bao giờ gộp dở dang.
        var check = await GitAsync(RepoRoot!, diff, "apply", "--check", "--whitespace=nowarn", "-");
        if (check.Code != 0) return check.Err.Trim();
        var r = await GitAsync(RepoRoot!, diff, "apply", "--whitespace=nowarn", "-");
        return r.Code == 0 ? null : r.Err.Trim();
    }

    public async Task RemoveAsync()
    {
        if (Isolated) await MustAsync(RepoRoot!, "worktree", "remove", "--force", WorktreeRoot!);
    }
}
