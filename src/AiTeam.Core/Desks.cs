namespace AiTeam.Core;

/// <summary>
/// Bàn làm việc riêng cho từng nhân viên. Mỗi người có một bản sao tách từ bản chung nên nhiều người sửa code cùng lúc
/// mà không đụng nhau; làm xong thì ghép ba chiều về bản chung.
/// </summary>
public partial class Workspace
{
    // Mọi thao tác đọc hoặc ghi trạng thái bản chung phải đi qua đây.
    readonly SemaphoreSlim _shared = new(1, 1);
    int _nextDesk;

    string DesksDir => WorktreeRoot + ".ban";

    async Task<T> SharedAsync<T>(Func<Task<T>> action)
    {
        EnsureLocked();
        await _shared.WaitAsync();
        try { return await action(); }
        finally { _shared.Release(); }
    }

    // Trạng thái hiện tại của bản sao này thành một commit không thuộc nhánh nào.
    async Task<string> FreezeAsync(string message)
    {
        await MustAsync(WorktreeRoot!, "add", "-A");
        var tree = (await MustAsync(WorktreeRoot!, "write-tree")).Trim();
        return tree == (await MustAsync(WorktreeRoot!, "rev-parse", BaseCommit + "^{tree}")).Trim()
            ? BaseCommit! : await CommitTreeAsync(WorktreeRoot!, tree, BaseCommit!, message);
    }

    async Task ResetToAsync(string commitOrTree, string baseCommit, IReadOnlyList<string> unresolved)
    {
        await MustAsync(WorktreeRoot!, "add", "-A");
        await MustAsync(WorktreeRoot!, "read-tree", "--reset", "-u", commitOrTree);
        await MustAsync(WorktreeRoot!, "update-ref", "--no-deref", "HEAD", baseCommit);
        BaseCommit = baseCommit;
        Unresolved = unresolved;
    }

    /// <summary>Mở một bàn làm việc mới, bắt đầu từ trạng thái hiện tại của bản chung.</summary>
    public Task<Workspace> OpenDeskAsync() => SharedAsync(async () =>
    {
        var start = await FreezeAsync("AI Team: bản chung");
        // Tên ngắn để công cụ build không vượt giới hạn độ dài đường dẫn của Windows.
        var tree = Path.Combine(Directory.CreateDirectory(DesksDir).FullName, (++_nextDesk).ToString());
        await MustAsync(RepoRoot!, "worktree", "add", "--detach", "--", tree, start);
        var work = Path.GetFullPath(Path.Combine(tree, Path.GetRelativePath(WorktreeRoot!, WorkDir)));
        Directory.CreateDirectory(work);
        var desk = new Workspace
        {
            ProjectDir = ProjectDir, WorkDir = Path.TrimEndingDirectorySeparator(work), Isolated = true,
            RepoRoot = RepoRoot, WorktreeRoot = tree, BaseCommit = start
        };
        desk.Acquire();
        return desk;
    });

    /// <summary>
    /// Ghép phần của một bàn vào bản chung. Có xung đột thì bản chung giữ nguyên, còn bàn đó nhận bản đã trộn
    /// kèm dấu xung đột để chính người làm hợp nhất. Trả về các file cần hợp nhất, rỗng là đã ghép xong.
    /// </summary>
    public Task<IReadOnlyList<string>> JoinAsync(Workspace desk) => SharedAsync<IReadOnlyList<string>>(async () =>
    {
        if (desk.Marked(null) is { Count: > 0 } marked) return marked;
        var team = await desk.FreezeAsync("AI Team: phần của nhân viên");
        if (team == desk.BaseCommit) return [];
        var ours = await FreezeAsync("AI Team: bản chung");
        var (merged, conflicts) = await MergeTreesAsync(desk.BaseCommit!, ours, team);
        if (conflicts.Count > 0) { await desk.ResetToAsync(merged, ours, conflicts); return conflicts; }
        await MustAsync(WorktreeRoot!, "read-tree", "--reset", "-u", merged);
        return [];
    });

    /// <summary>Đưa bàn về đúng trạng thái mới nhất của bản chung để làm tiếp.</summary>
    public Task RefreshDeskAsync(Workspace desk) => SharedAsync(async () =>
    {
        var ours = await FreezeAsync("AI Team: bản chung");
        await desk.ResetToAsync(ours, ours, []);
        return true;
    });

    /// <summary>Dọn mọi bàn làm việc, kể cả bàn còn sót khi app bị tắt giữa chừng.</summary>
    public async Task CloseDesksAsync(IEnumerable<Workspace>? desks = null)
    {
        foreach (var d in desks ?? []) d.Dispose();
        if (!Isolated || !Directory.Exists(DesksDir) || !Plain(DesksDir)) return;
        // Tiến trình build vừa dừng có thể còn giữ file một lúc. Vẫn không được thì để lần sau dọn tiếp.
        foreach (var dir in Directory.GetDirectories(DesksDir))
            for (var i = 0; i < 3 && (await GitAsync(RepoRoot!, null, "worktree", "remove", "--force", "--", dir)).Code != 0; i++)
                await Task.Delay(700);
        try { if (Directory.GetDirectories(DesksDir).Length == 0) Directory.Delete(DesksDir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
