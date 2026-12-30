using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

/// <summary>Trạng thái GitHub CLI để giao diện bật nút hoặc hướng dẫn đăng nhập.</summary>
public enum GitHubState { Missing, NotAuthenticated, Ready, Error }

/// <summary>Kết quả thao tác. Đọc Value khi State là Ready, hiển thị Message khi có lỗi.</summary>
public record GitHubResult<T>(GitHubState State, string Message, T? Value = default);

/// <summary>Thông tin PR trả về từ gh.</summary>
public record GitHubPullRequest(int Number, string Title, string State, string Url, DateTimeOffset UpdatedAt,
    string HeadRefName, string BaseRefName, bool IsDraft);

/// <summary>Thông tin issue trả về từ gh.</summary>
public record GitHubIssue(int Number, string Title, string State, string Url, DateTimeOffset UpdatedAt);

/// <summary>Gọi gh trong dự án. Có thể chỉ rõ đường dẫn gh nếu chưa có trong PATH.</summary>
public sealed class GitHubService(string directory, TimeSpan? networkTimeout = null, string executable = "gh")
{
    static readonly Dictionary<string, string> EnvironmentFlags = new()
    {
        ["GH_PROMPT_DISABLED"] = "1", ["GH_NO_UPDATE_NOTIFIER"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0", ["NO_COLOR"] = "1"
    };
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true
    };
    readonly string _dir = Path.GetFullPath(directory);
    readonly TimeSpan _timeout = networkTimeout ?? TimeSpan.FromMinutes(2);

    async Task<GitHubResult<T>> Run<T>(CancellationToken ct, string[] args, Func<string, T> parse,
        string? input = null, bool auth = false)
    {
        try
        {
            var result = await CliProcess.RunAsync(executable, _dir, args, input, ct, _timeout, EnvironmentFlags);
            if (result.Code == 0) return new(GitHubState.Ready, "", parse(result.Out.Trim()));
            if (auth) return new(GitHubState.NotAuthenticated, "Không xác nhận được đăng nhập GitHub. Kiểm tra kết nối và chạy gh auth login.");
            if (result.Code == 4) return new(GitHubState.NotAuthenticated, "Hãy đăng nhập bằng gh auth login.");
            return new(GitHubState.Error, $"Lệnh gh {args[0]} thất bại. Kiểm tra dự án, kết nối và quyền truy cập.");
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3 && Directory.Exists(_dir))
        {
            return new(GitHubState.Missing, "Chưa tìm thấy GitHub CLI. Hãy cài gh và kiểm tra PATH.");
        }
        catch (Win32Exception) { return new(GitHubState.Error, "Không khởi chạy được gh tại thư mục dự án."); }
        catch (JsonException) { return new(GitHubState.Error, "Không đọc được dữ liệu JSON từ gh."); }
        catch (TimeoutException e) { return new(GitHubState.Error, e.Message); }
    }

    /// <summary>Kiểm tra cài đặt và đăng nhập bằng gh, không lấy token.</summary>
    public async Task<GitHubResult<bool>> GetStatusAsync(CancellationToken ct = default)
    {
        var version = await Run(ct, ["--version"], _ => true);
        if (version.State != GitHubState.Ready) return version;
        return await Run(ct, ["auth", "status", "--active"], _ => true, auth: true);
    }

    async Task<GitHubResult<T>> Authenticated<T>(CancellationToken ct, Func<Task<GitHubResult<T>>> action)
    {
        var status = await GetStatusAsync(ct);
        if (status.State != GitHubState.Ready) return new(status.State, status.Message);
        return await action();
    }

    Task<GitHubResult<IReadOnlyList<T>>> List<T>(string kind, string fields, int limit, CancellationToken ct)
    {
        if (limit <= 0) throw new ArgumentException("Số mục cần lấy phải lớn hơn 0.");
        return Authenticated(ct, () => Run<IReadOnlyList<T>>(ct,
            [kind, "list", "--state", "all", "--limit", limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--json", "number,title,state,url,updatedAt" + fields],
            output => JsonSerializer.Deserialize<List<T>>(output, Json) ?? throw new JsonException()));
    }

    /// <summary>Liệt kê PR ở mọi trạng thái, tối đa 30 mục theo mặc định.</summary>
    public Task<GitHubResult<IReadOnlyList<GitHubPullRequest>>> ListPullRequestsAsync(int limit = 30, CancellationToken ct = default) =>
        List<GitHubPullRequest>("pr", ",headRefName,baseRefName,isDraft", limit, ct);

    /// <summary>Liệt kê issue ở mọi trạng thái.</summary>
    public Task<GitHubResult<IReadOnlyList<GitHubIssue>>> ListIssuesAsync(int limit = 30, CancellationToken ct = default) =>
        List<GitHubIssue>("issue", "", limit, ct);

    public record Repository(string Url, string Visibility);

    public Task<GitHubResult<Repository>> RepositoryAsync(CancellationToken ct = default) =>
        Run(ct, ["repo", "view", "--json", "url,visibility"],
            output => JsonSerializer.Deserialize<Repository>(output, Json) ?? throw new JsonException());

    /// <summary>Tạo PR từ nhánh đã đẩy lên GitHub và trả về URL.</summary>
    public Task<GitHubResult<string>> CreatePullRequestAsync(string title, string body, string head, string baseBranch,
        CancellationToken ct = default, string? repository = null) => Authenticated<string>(ct, async () =>
    {
        if (string.IsNullOrWhiteSpace(title) || title.Contains('\0')) throw new ArgumentException("Tiêu đề PR không hợp lệ.");
        var git = new GitService(_dir);
        await git.CheckBranchAsync(head, ct);
        await git.CheckBranchAsync(baseBranch, ct);
        string[] destination = repository == null ? [] : ["--repo", repository];
        return await Run(ct, ["pr", "create", .. destination, "--title", title, "--body-file", "-", "--head", head, "--base", baseBranch],
            output => output, body);
    });

    /// <summary>Tạo repo mặc định riêng tư và thêm origin. Gọi GitService.PushAsync khi cần tải commit lên.</summary>
    public Task<GitHubResult<string>> CreateRepositoryAsync(string name, bool isPrivate = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || !Regex.IsMatch(name, @"\A(?:[\w][\w.-]*/)?[\w.][\w.-]*\z")
            || name.Split('/').Any(s => s is "." or ".."))
            throw new ArgumentException("Tên kho phải có dạng tên-kho hoặc chủ-sở-hữu/tên-kho.");
        return Authenticated<string>(ct, async () =>
        {
            if (await new GitService(_dir).GetOriginAsync(ct) != null)
                return new(GitHubState.Error, "Dự án đã có origin.");
            return await Run(ct, ["repo", "create", name, isPrivate ? "--private" : "--public", "--source=.", "--remote=origin"],
                output => output);
        });
    }
}
