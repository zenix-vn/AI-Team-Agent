using System.Text.Json;

namespace AiTeam.Core;

public record WorkspaceMetadata(Workspace Workspace, string Request)
{
    public override string ToString() => $"{Workspace.ProjectDir} · {Request}";
}

public partial class Workspace
{
    FileStream? _lease;

    void Acquire() => _lease = new FileStream(WorktreeRoot + ".lock", FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    void EnsureLocked()
    {
        if (_lease == null) throw new InvalidOperationException("Bản sao chưa được mở.");
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _lease = null;
    }

    static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    // Chỉ nhận thư mục con trực tiếp đúng tên file JSON. Kiểm tra cả hai chiều liên kết Git.
    public static async Task<WorkspaceMetadata?> OpenAsync(string storage, string json)
    {
        Workspace? ws = null;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storage));
            if (!Same(Path.GetDirectoryName(Path.GetFullPath(json))!, root) ||
                !json.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !Plain(root) || !Plain(json)) return null;
            var tree = Path.GetFullPath(json)[..^5];
            if (!Directory.Exists(tree) || !Plain(tree) || !Plain(Path.Combine(tree, ".git"))) return null;
            var data = JsonSerializer.Deserialize<WorkspaceMetadata>(await File.ReadAllTextAsync(json));
            if (data?.Workspace is not { Isolated: true, RepoRoot: { } repo, BaseCommit: { } head } candidate ||
                data.Request == null || !tree.Equals(candidate.WorktreeRoot, StringComparison.OrdinalIgnoreCase) ||
                !Path.IsPathFullyQualified(repo) || !Path.IsPathFullyQualified(candidate.ProjectDir) ||
                head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigit)) return null;

            // ProjectDir có thể đi qua junction hoặc ổ subst nên chỉ so đường dẫn bên trong bản sao; Git so phần còn lại.
            var work = Path.GetFullPath(candidate.WorkDir);
            var relative = Path.GetRelativePath(tree, work);
            if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Contains("..")) return null;
            for (var d = new DirectoryInfo(work); d != null && !Same(d.FullName, tree); d = d.Parent)
                if (!Plain(d.FullName)) return null;
            if (File.Exists(tree + ".lock") && !Plain(tree + ".lock")) return null;
            // Không cho JSON chọn một thư mục tuỳ ý làm thư mục chạy git.
            if (!File.Exists(Path.Combine(tree, ".git"))) return null;
            candidate.Acquire();
            ws = candidate;
            ws.Request = data.Request;
            async Task<string> Resolve(string dir, string arg) =>
                (await MustAsync(dir, "rev-parse", "--path-format=absolute", arg)).TrimEnd('\r', '\n');
            var common = await Resolve(tree, "--git-common-dir");
            var admin = await Resolve(tree, "--git-dir");
            if (!Same(await Resolve(tree, "--show-toplevel"), tree) ||
                !Same(Path.GetDirectoryName(admin)!, Path.Combine(common, "worktrees")) ||
                !Same(File.ReadAllText(Path.Combine(admin, "gitdir")).TrimEnd(), Path.Combine(tree, ".git")) ||
                !Same(await Resolve(repo, "--show-toplevel"), repo) ||
                !Same(await Resolve(repo, "--git-common-dir"), common) ||
                !Same(await Resolve(candidate.ProjectDir, "--show-toplevel"), repo) ||
                !Same(await Resolve(work, "--show-toplevel"), tree) ||
                await MustAsync(work, "rev-parse", "--show-prefix") != await MustAsync(candidate.ProjectDir, "rev-parse", "--show-prefix") ||
                (await MustAsync(tree, "cat-file", "-t", head)).Trim() != "commit") return null;
            var dirty = await MustAsync(tree, "--no-optional-locks", "status", "--porcelain", "-z", "--untracked-files=all");
            if (dirty.Length == 0 && (await MustAsync(tree, "diff", "--no-renames", "--no-ext-diff", "--name-only", "-z", head, "HEAD")).Length == 0)
                return null;
            ws = null; // Bên gọi giữ khoá cho đến Dispose.
            return data;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { return null; }
        finally { ws?.Dispose(); }
    }

    public static async Task<List<WorkspaceMetadata>> DiscoverAsync(string storage)
    {
        var list = new List<WorkspaceMetadata>();
        if (!Directory.Exists(storage)) return list;
        foreach (var file in Directory.GetFiles(storage, "*.json"))
        {
            if (await OpenAsync(storage, file) is not { } item) continue;
            item.Workspace.Dispose();
            list.Add(item);
        }
        return list;
    }
}
