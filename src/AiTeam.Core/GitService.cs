using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

/// <summary>Đường dẫn từ gốc repo, mã XY của Git và tên cũ nếu đổi tên.</summary>
public record GitFileChange(string Path, char IndexStatus, char WorkTreeStatus, string? OriginalPath = null);

/// <summary>Nhánh null khi HEAD tách rời. File sửa sau khi stage xuất hiện ở cả hai danh sách.</summary>
public record GitStatus(string? Branch, string? Upstream, int Ahead, int Behind,
    IReadOnlyList<GitFileChange> Staged, IReadOnlyList<GitFileChange> Unstaged,
    IReadOnlyList<GitFileChange> Untracked, IReadOnlyList<GitFileChange> Conflicts);

/// <summary>Thông tin một commit trong lịch sử.</summary>
public record GitCommit(string Hash, string Author, string Email, DateTimeOffset Date, string Subject);

/// <summary>Thao tác Git tại thư mục dự án. Mặc định chờ tối đa hai phút cho mỗi lệnh mạng.</summary>
public sealed class GitService(string directory, TimeSpan? networkTimeout = null)
{
    readonly string _dir = Path.GetFullPath(directory);
    readonly TimeSpan _timeout = networkTimeout ?? TimeSpan.FromMinutes(2);

    async Task<(int Code, string Out, string Err)> Run(CancellationToken ct, string[] args,
        string? input = null, bool network = false)
    {
        try
        {
            return await Workspace.RunGitAsync(_dir, input, args, ct, network ? _timeout : null);
        }
        catch (Win32Exception e)
        {
            throw new InvalidOperationException("Không chạy được Git. Kiểm tra cài đặt Git và thư mục dự án.", e);
        }
    }

    async Task<string> Execute(CancellationToken ct, string[] args, string? input = null, bool network = false)
    {
        var result = await Run(ct, args, input, network);
        if (result.Code != 0)
        {
            var command = args[0] == "--literal-pathspecs" ? args[1] : args[0];
            var reason = command switch
            {
                "pull" => "Không thể kéo thay đổi bằng fast-forward. Kiểm tra upstream và các commit cục bộ.",
                "push" => "Không thể đẩy nhánh. Kiểm tra quyền truy cập và lịch sử trên remote.",
                "fetch" => "Không thể cập nhật từ remote.",
                "clone" => "Không thể clone dự án. Kiểm tra URL, kết nối và quyền truy cập.",
                "commit" => "Không thể commit các file đã chọn.",
                "status" or "rev-parse" => "Không đọc được thông tin kho Git trong thư mục dự án.",
                _ => $"Lệnh Git {command} thất bại."
            };
            throw new InvalidOperationException($"{reason} {result.Err.Trim()}");
        }
        return result.Out;
    }

    internal Task<string> Git(CancellationToken ct, params string[] args) => Execute(ct, args);

    /// <summary>Đọc trạng thái toàn repo, gồm cả file mới bên trong thư mục mới.</summary>
    public async Task<GitStatus> StatusAsync(CancellationToken ct = default)
    {
        var raw = await Git(ct, "status", "--porcelain=v2", "--branch", "--ahead-behind",
            "--find-renames", "--untracked-files=all", "-z");
        string? branch = null, upstream = null;
        int ahead = 0, behind = 0;
        List<GitFileChange> staged = [], unstaged = [], untracked = [], conflicts = [];
        var entries = raw.Split('\0');
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.StartsWith("# branch.head "))
                branch = entry[14..] == "(detached)" ? null : entry[14..];
            else if (entry.StartsWith("# branch.upstream ")) upstream = entry[18..];
            else if (entry.StartsWith("# branch.ab "))
            {
                var counts = entry[12..].Split(' ');
                ahead = int.Parse(counts[0][1..], CultureInfo.InvariantCulture);
                behind = int.Parse(counts[1][1..], CultureInfo.InvariantCulture);
            }
            else if (entry.StartsWith("? ")) untracked.Add(new(entry[2..], '?', '?'));
            else if (entry.Length > 0 && entry[0] is '1' or '2' or 'u')
            {
                // Chỉ tách các cột cố định. Phần còn lại là tên nguyên văn, kể cả khoảng trắng.
                var fields = entry.Split(' ', entry[0] switch { '1' => 9, '2' => 10, _ => 11 });
                var change = new GitFileChange(fields[^1], fields[1][0], fields[1][1],
                    entry[0] == '2' ? entries[++i] : null);
                if (entry[0] == 'u') conflicts.Add(change);
                else
                {
                    if (change.IndexStatus != '.') staged.Add(change);
                    if (change.WorkTreeStatus != '.') unstaged.Add(change);
                }
            }
        }
        return new(branch, upstream, ahead, behind, staged, unstaged, untracked, conflicts);
    }

    static string FilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains('\0'))
            throw new ArgumentException("Cần đường dẫn file tương đối từ gốc repo.");
        var normalized = path.Replace(Path.DirectorySeparatorChar, '/');
        if (normalized.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException("Đường dẫn file không hợp lệ.");
        return normalized;
    }

    async Task<GitService> Root(CancellationToken ct) =>
        new((await Git(ct, "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n'), _timeout);

    /// <summary>Xem diff của file theo tên từ StatusAsync, mặc định so với index. Hỗ trợ file mới.</summary>
    public async Task<string> DiffAsync(string path, bool staged = false, CancellationToken ct = default)
    {
        path = FilePath(path);
        var root = await Root(ct);
        var status = await root.StatusAsync(ct);
        if (!staged && status.Untracked.Any(f => f.Path == path))
        {
            var diff = await root.Run(ct, ["diff", "--no-index", "--no-ext-diff", "--no-textconv", "--", "/dev/null", path]);
            if (diff.Code is 0 or 1) return diff.Out;
            throw new InvalidOperationException($"Không đọc được thay đổi của file. {diff.Err.Trim()}");
        }
        var file = (staged ? status.Staged : status.Unstaged).FirstOrDefault(f => f.Path == path);
        string[] paths = file?.OriginalPath is { } old ? [old, path] : [path];
        string[] options = staged ? ["--cached"] : [];
        return await root.Git(ct, ["--literal-pathspecs", "diff", "--no-ext-diff", "--no-textconv",
            .. options, "--", .. paths]);
    }

    /// <summary>Lấy các commit gần nhất của HEAD, mới nhất trước.</summary>
    public async Task<IReadOnlyList<GitCommit>> HistoryAsync(int limit = 100, CancellationToken ct = default)
    {
        if (limit < 1) throw new ArgumentException("Số commit cần đọc phải lớn hơn 0.");
        if ((await Run(ct, ["rev-parse", "--verify", "--quiet", "HEAD"])).Code == 1) return [];
        var log = await Git(ct, "log", "-z", "--no-show-signature", "--format=%H%x00%an%x00%ae%x00%aI%x00%s",
            "-n", limit.ToString(CultureInfo.InvariantCulture), "--");
        var fields = log.Split('\0');
        List<GitCommit> commits = [];
        for (int i = 0; i + 4 < fields.Length; i += 5)
            commits.Add(new(fields[i], fields[i + 1], fields[i + 2],
                DateTimeOffset.Parse(fields[i + 3], CultureInfo.InvariantCulture), fields[i + 4]));
        return commits;
    }

    /// <summary>Liệt kê tên các nhánh cục bộ.</summary>
    public async Task<IReadOnlyList<string>> BranchesAsync(CancellationToken ct = default) =>
        (await Git(ct, "for-each-ref", "--format=%(refname:strip=2)", "refs/heads/"))
            .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    internal async Task CheckBranchAsync(string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('-') || name.Contains('\0'))
            throw new ArgumentException("Tên nhánh không hợp lệ.");
        var check = await Run(ct, ["check-ref-format", "--branch", name]);
        if (check.Code != 0 || check.Out.TrimEnd('\r', '\n') != name)
            throw new ArgumentException("Tên nhánh không hợp lệ.");
    }

    /// <summary>Tạo nhánh tại HEAD, tuỳ chọn chuyển sang nhánh đó.</summary>
    public async Task CreateBranchAsync(string name, bool switchTo = false, CancellationToken ct = default)
    {
        await CheckBranchAsync(name, ct);
        if (switchTo) await Git(ct, "switch", "-c", name);
        else await Git(ct, "branch", "--", name);
    }

    /// <summary>Chuyển sang nhánh có sẵn, giữ các thay đổi cục bộ nếu Git cho phép.</summary>
    public async Task SwitchBranchAsync(string name, CancellationToken ct = default)
    {
        await CheckBranchAsync(name, ct);
        await Git(ct, "switch", "--", name);
    }

    internal async Task CheckIdentityAsync(CancellationToken ct)
    {
        foreach (var key in new[] { "user.name", "user.email" })
        {
            var value = await Run(ct, ["config", "--get", key]);
            if (value.Code != 0 || string.IsNullOrWhiteSpace(value.Out))
                throw new InvalidOperationException($"Chưa cấu hình {key}. Hãy đặt user.name và user.email trong Git trước khi commit.");
        }
    }

    /// <summary>Commit nội dung hiện tại của các file đã chọn. File đổi tên lấy cả tên cũ và mới.</summary>
    public async Task CommitAsync(string message, IEnumerable<string> files, CancellationToken ct = default)
    {
        var selected = files.Select(FilePath).ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0 || string.IsNullOrWhiteSpace(message) || message.Contains('\0'))
            throw new ArgumentException("Cần chọn file và nhập nội dung commit.");
        var root = await Root(ct);
        await root.CheckIdentityAsync(ct);
        var status = await root.StatusAsync(ct);
        if (status.Conflicts.Count != 0)
            throw new InvalidOperationException("Hãy giải quyết xung đột trước khi commit.");
        var changed = status.Staged.Concat(status.Unstaged).Concat(status.Untracked).ToLookup(f => f.Path);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in selected)
        {
            if (!changed.Contains(path)) throw new ArgumentException($"File không có trong danh sách thay đổi: {path}");
            paths.Add(path);
            foreach (var f in changed[path])
                if (f.IndexStatus == 'R' && f.OriginalPath != null) paths.Add(f.OriginalPath);
        }
        var added = status.Untracked.Where(f => selected.Contains(f.Path)).Select(f => f.Path).ToArray();
        try
        {
            // --only cần biết tên file mới. -N chỉ khai báo tên, không stage nội dung.
            if (added.Length > 0)
                await root.Execute(ct, ["--literal-pathspecs", "add", "-N", "--pathspec-from-file=-", "--pathspec-file-nul", "--"],
                    string.Join('\0', added) + '\0');
            await root.Execute(ct, ["--literal-pathspecs", "commit", "--only", "-m", message,
                "--pathspec-from-file=-", "--pathspec-file-nul", "--"], string.Join('\0', paths) + '\0');
        }
        catch when (added.Length > 0)
        {
            // Khi bị huỷ hoặc hook từ chối, chỉ bỏ các dấu intent-to-add vẫn còn.
            var after = await root.StatusAsync(CancellationToken.None);
            var pending = after.Unstaged.Where(f => f.IndexStatus == '.' && f.WorkTreeStatus == 'A'
                && added.Contains(f.Path)).Select(f => f.Path).ToArray();
            if (pending.Length > 0)
                await root.Git(CancellationToken.None, ["update-index", "--force-remove", "--", .. pending]);
            throw;
        }
    }

    internal static void CheckUrl(string url)
    {
        if (!string.IsNullOrWhiteSpace(url) && !url.StartsWith('-') && !url.Any(char.IsWhiteSpace)
            && !url.Any(char.IsControl) && !url.Contains('\\'))
        {
            if (Regex.IsMatch(url, @"\Agit@[a-zA-Z0-9][a-zA-Z0-9.-]*:.+\z")) return;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "ssh"
                && url.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase)
                && uri.Host.Length > 0 && !uri.Host.StartsWith('-') && uri.AbsolutePath.Length > 1
                && !uri.UserInfo.Contains(':') && uri.Query == "" && uri.Fragment == "") return;
        }
        throw new ArgumentException("URL không hợp lệ. Dùng https://host/repo, ssh://git@host/repo hoặc git@host:path.");
    }

    /// <summary>Đọc URL origin, trả về null nếu chưa có.</summary>
    public async Task<string?> GetOriginAsync(CancellationToken ct = default)
    {
        var result = await Run(ct, ["remote", "get-url", "origin"]);
        if (result.Code == 2) return null;
        if (result.Code != 0) throw new InvalidOperationException($"Không đọc được origin. {result.Err.Trim()}");
        return result.Out.TrimEnd('\r', '\n');
    }

    /// <summary>Thêm origin mới, Git sẽ từ chối nếu đã tồn tại.</summary>
    public async Task AddOriginAsync(string url, CancellationToken ct = default)
    {
        CheckUrl(url);
        await Git(ct, "remote", "add", "--", "origin", url);
    }

    /// <summary>Cập nhật thông tin từ remote mặc định.</summary>
    public Task FetchAsync(CancellationToken ct = default) => Execute(ct, ["fetch"], network: true);

    /// <summary>Chỉ kéo thay đổi nếu có thể tiến thẳng tới commit mới.</summary>
    public Task PullAsync(CancellationToken ct = default) =>
        Execute(ct, ["pull", "--ff-only", "--no-rebase"], network: true);

    /// <summary>Đẩy đúng nhánh hiện tại. Lần đầu đặt upstream cùng tên trên origin.</summary>
    public Task PushAsync(CancellationToken ct = default) => PushToAsync(null, ct);

    public record Destination(string Local, string Remote, string Target, string Url, bool First);

    public async Task<Destination> DestinationAsync(CancellationToken ct = default)
    {
        var local = (await Git(ct, "symbolic-ref", "--quiet", "HEAD")).TrimEnd('\r', '\n');
        if (!local.StartsWith("refs/heads/", StringComparison.Ordinal))
            throw new InvalidOperationException("Hãy chuyển sang một nhánh cục bộ trước khi đẩy.");
        await CheckBranchAsync(local["refs/heads/".Length..], ct);
        var upstream = (await Git(ct, "for-each-ref", "--format=%(upstream:remotename)%00%(upstream:remoteref)", local))
            .TrimEnd('\r', '\n').Split('\0');
        if (upstream.Length != 2) throw new InvalidOperationException("Nhánh chưa có commit để đẩy.");
        var first = upstream[0].Length == 0;
        var remote = first ? "origin" : upstream[0];
        var target = first ? local : upstream[1];
        if (remote.StartsWith('-') || !target.StartsWith("refs/heads/", StringComparison.Ordinal))
            throw new InvalidOperationException("Upstream của nhánh không hợp lệ.");
        await CheckBranchAsync(target["refs/heads/".Length..], ct);
        var urls = (await Git(ct, "remote", "get-url", "--push", "--all", "--", remote)).TrimEnd().Split('\n');
        if (urls.Length != 1) throw new InvalidOperationException("Cần đúng một URL đẩy.");
        return new(local, remote, target, urls[0], first);
    }

    public async Task PushToAsync(Destination? confirmed, CancellationToken ct = default)
    {
        var destination = await DestinationAsync(ct);
        if (confirmed != null && destination != confirmed)
            throw new InvalidOperationException("Đích đẩy đã thay đổi. Hãy xác nhận lại.");
        var (local, remote, target, _, first) = destination;
        string[] options = first ? ["--set-upstream"] : [];
        await Execute(ct, ["push", "--no-mirror", "--no-follow-tags", .. options, "--", remote, $"{local}:{target}"], network: true);
    }

    internal Task<string> CloneAsync(string url, string target, CancellationToken ct)
    {
        CheckUrl(url);
        return Execute(ct, ["clone", "--", url, target], network: true);
    }
}
