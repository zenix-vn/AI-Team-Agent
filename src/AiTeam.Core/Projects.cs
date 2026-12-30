namespace AiTeam.Core;

/// <summary>Dự án trong danh sách. LastOpened là thời điểm mở gần nhất.</summary>
public record ProjectInfo(Guid Id, string Name, string Path, string Description, bool Pinned, DateTimeOffset LastOpened);

/// <summary>Danh sách dự án trong file JSON riêng. Có thể truyền Settings.KnownProjects() cho Import.</summary>
public sealed class ProjectStore(string file)
{
    readonly JsonFile<ProjectInfo> _store = new(file, Valid);

    readonly JsonFile<string> _removed = new(file + ".removed.json");

    static bool Valid(List<ProjectInfo> items) =>
        items.All(p => p.Id != Guid.Empty && !string.IsNullOrWhiteSpace(p.Name) && !p.Name.StartsWith('-') && !p.Name.Contains('\0')
            && Path.IsPathFullyQualified(p.Path) && p.Description != null)
        && items.Select(p => p.Id).Distinct().Count() == items.Count
        && items.Select(p => ProjectPaths.Full(p.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count() == items.Count;

    /// <summary>Đọc danh sách, báo InvalidDataException và giữ bản .bak nếu dữ liệu hỏng.</summary>
    public IReadOnlyList<ProjectInfo> Load() => _store.Read();

    static void CheckPath(IEnumerable<ProjectInfo> items, string path, Guid? except = null)
    {
        if (items.Any(p => p.Id != except && ProjectPaths.Same(p.Path, path)))
            throw new InvalidOperationException("Đường dẫn dự án đã có trong danh sách.");
    }

    static ProjectInfo Make(string path, string? name, string description, bool pinned)
    {
        if (name == null) name = Path.GetFileName(path) is { Length: > 0 } leaf ? leaf : path;
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('-') || name.Contains('\0'))
            throw new ArgumentException("Tên dự án không hợp lệ.");
        if (description == null) throw new ArgumentException("Mô tả dự án không hợp lệ.");
        return new(Guid.NewGuid(), name, path, description, pinned, DateTimeOffset.Now);
    }

    /// <summary>Đăng ký dự án. Tên mặc định lấy từ thư mục.</summary>
    public ProjectInfo Add(string path, string? name = null, string description = "", bool pinned = false)
    {
        var project = Make(ProjectPaths.Full(path), name, description, pinned);
        _store.Update(items =>
        {
            CheckPath(items, project.Path);
            _removed.Update(paths => paths.RemoveAll(p => ProjectPaths.Same(p, project.Path)));
            items.Add(project);
        });
        return project;
    }

    /// <summary>Lưu thay đổi theo Id, kể cả ghim và thời điểm mở.</summary>
    public void Update(ProjectInfo project)
    {
        var path = ProjectPaths.Full(project.Path);
        _store.Update(items =>
        {
            int index = items.FindIndex(p => p.Id == project.Id);
            if (index == -1) throw new InvalidOperationException("Không tìm thấy dự án trong danh sách.");
            CheckPath(items, path, project.Id);
            items[index] = project with { Path = path };
        });
    }

    /// <summary>Chỉ gỡ bản ghi, giữ nguyên mọi file và thư mục của dự án.</summary>
    public bool Remove(Guid id)
    {
        bool removed = false;
        _store.Update(items =>
        {
            var project = items.FirstOrDefault(p => p.Id == id);
            if (project == null) return;
            _removed.Update(paths => paths.Add(ProjectPaths.Full(project.Path)));
            removed = items.Remove(project);
        });
        return removed;
    }

    /// <summary>Nhập các đường dẫn cũ chưa có trong danh sách và trả về số dự án vừa thêm.</summary>
    public int Import(IEnumerable<string> paths)
    {
        int count = 0;
        _store.Update(items =>
        {
            var known = items.Select(p => ProjectPaths.Full(p.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            known.UnionWith(_removed.Read());
            foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                var full = ProjectPaths.Full(path);
                if (!known.Add(full)) continue;
                items.Add(Make(full, null, "", false));
                count++;
            }
        });
        return count;
    }

    ProjectInfo Prepare(string path, string? name, string description)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('-'))
            throw new ArgumentException("Đường dẫn dự án không hợp lệ.");
        var project = Make(ProjectPaths.Full(path), name, description, false);
        CheckPath(Load(), project.Path);
        if (File.Exists(project.Path) || Directory.Exists(project.Path) && Directory.EnumerateFileSystemEntries(project.Path).Any())
            throw new InvalidOperationException("Thư mục đích đã có nội dung. Hãy chọn thư mục trống.");
        return project;
    }

    /// <summary>Tạo dự án có README, .gitignore và commit đầu tiên. Cần cấu hình danh tính Git trước.</summary>
    public async Task<ProjectInfo> CreateAsync(string path, string? name = null, string description = "", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = Prepare(path, name, description);
        Directory.CreateDirectory(project.Path);
        // Chỉ xuất các file khi khởi tạo và commit thành công, để có thể thử lại nếu thiếu danh tính.
        var temp = Directory.CreateDirectory(Path.Combine(project.Path, $".aiteam-{Guid.NewGuid():N}")).FullName;
        try
        {
            var git = new GitService(temp);
            await git.Git(ct, "init", "--initial-branch=main", "--", ".");
            await git.CheckIdentityAsync(ct);
            await File.WriteAllTextAsync(Path.Combine(temp, "README.md"), $"# {project.Name}\n\n{description}\n", ct);
            await File.WriteAllTextAsync(Path.Combine(temp, ".gitignore"), ".vs/\nbin/\nobj/\nnode_modules/\n.env\n", ct);
            await git.Git(ct, "add", "-f", "--", "README.md", ".gitignore");
            await git.Git(ct, "commit", "-m", "Khởi tạo dự án", "--", "README.md", ".gitignore");
            ct.ThrowIfCancellationRequested();
            if (Directory.EnumerateFileSystemEntries(project.Path).Any(p => p != temp))
                throw new InvalidOperationException("Thư mục đích đã có nội dung.");
            foreach (var file in new[] { "README.md", ".gitignore" })
                File.Move(Path.Combine(temp, file), Path.Combine(project.Path, file));
            Directory.Move(Path.Combine(temp, ".git"), Path.Combine(project.Path, ".git"));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(temp, recursive: true);
        }
        return Add(project.Path, project.Name, description);
    }

    /// <summary>Clone vào thư mục trống và đăng ký dự án khi Git thành công.</summary>
    public async Task<ProjectInfo> CloneAsync(string url, string path, string? name = null,
        string description = "", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        GitService.CheckUrl(url);
        var project = Prepare(path, name, description);
        Directory.CreateDirectory(project.Path);
        await new GitService(project.Path).CloneAsync(url, project.Path, ct);
        return Add(project.Path, project.Name, description);
    }
}
