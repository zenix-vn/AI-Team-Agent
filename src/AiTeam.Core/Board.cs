using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiTeam.Core;

/// <summary>
/// Quy trình: giám đốc tiếp nhận, phòng phân tích lập hồ sơ, giám đốc thiết kế dự án, khách duyệt; các phòng chuyên môn phân tích và giám đốc chia việc,
/// thiết kế giao diện, giám đốc rồi khách duyệt giao diện, cắt giao diện, lập trình, kiểm thử, giám đốc nghiệm thu, khách nghiệm thu, bàn giao.
/// Khách góp ý ở bước nào thì công ty tiếp nhận, phân tích, bổ sung tài liệu rồi trình lại.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CompanyStage>))]
public enum CompanyStage { Reception, Intake, Planning, Approval, Briefing, Design, DesignReview, DesignApproval, Slicing, Production, Testing, Acceptance, ClientReview, Delivered, Stopped }

public enum JobState { Waiting, Working, Merging, Done, Failed, Blocked, Canceled }

/// <summary>Met: null là chưa nghiệm thu tới.</summary>
public record Requirement(string Id, string Title, string Accept, bool? Met = null, string Note = "");

/// <summary>Một ca kiểm thử mà tester đã chạy. Req: mã yêu cầu được kiểm.</summary>
public record TestCase(string Req, string Title, bool Ok, string Note);

/// <summary>Hồ sơ dự án do phòng phân tích lập từ yêu cầu của chủ đầu tư.</summary>
public record ProjectBrief(string Name, string Description, List<string> Goals, List<Requirement> Requirements, List<string> Assumptions)
{
    public string ToText() => Description +
        (Requirements.Count == 0 ? "" : "\n\n**Yêu cầu**\n" + string.Join("\n", Requirements.Select(r => $"- {r.Id}. {r.Title}" + (r.Accept == "" ? "" : $" (đạt khi: {r.Accept})")))) +
        (Assumptions.Count == 0 ? "" : "\n\n**Công ty tự quyết định vì yêu cầu chưa nói rõ**\n" + string.Join("\n", Assumptions.Select(x => "- " + x)));
}

/// <summary>Một phiên bản của một tài liệu dự án. Change: bản này sửa gì so với bản trước, rỗng ở bản đầu.</summary>
public record ProjectDoc(string Title, string By, int Version, string Text, string Change, DateTimeOffset At);

/// <summary>Một phần việc của một nhân viên, kể cả phân tích, lập kế hoạch và kiểm định. Staff: Id của chức vụ. CoverFor: chức vụ mà người này đang làm thay.</summary>
public record Job(string Id, string Title, string Brief, string Dept, string Role, string Person, AgentKind? Agent, string Model,
    JobState State, IReadOnlyList<string> After, IReadOnlyList<string> Covers, string Activity,
    DateTimeOffset? Started, TimeSpan Worked, double? Usd, string Report, bool Planned, string Staff = "", string CoverFor = "")
{
    [JsonIgnore] public bool Active => State is JobState.Working or JobState.Merging;
}

/// <summary>Ảnh chụp công ty tại một thời điểm. PausedUntil: mọi AI đều nghỉ nên công ty đóng cửa tới lúc đó. Không đổi sau khi tạo nên giao diện đọc từ luồng nào cũng được.</summary>
public record CompanyBoard(string Request, DateTimeOffset Started, CompanyStage Stage, ProjectBrief? Brief, string Plan,
    IReadOnlyList<Job> Jobs, int Percent, string Result, IReadOnlyList<TestCase> Tests, IReadOnlyList<CompanyStage> Skipped,
    CompanyStage Reached, DateTimeOffset? Ended = null, DateTimeOffset? PausedUntil = null,
    IReadOnlyList<ProjectDoc>? Docs = null)
{
    public static readonly string[] Departments =
        ["Ban giám đốc", "Phòng Phân tích", "Phòng Thiết kế", "Phòng Kỹ thuật", "Phòng Kiểm định", "Phòng Tài liệu"];
}

/// <summary>Giữ hồ sơ công ty gần nhất của từng dự án để xem lại sau khi mở lại app.</summary>
public class BoardStore(string directory)
{
    string FileOf(string project) => Path.Combine(directory, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project)).ToUpperInvariant())))[..24] + ".json");

    public void Save(string project, CompanyBoard board)
    {
        Directory.CreateDirectory(directory);
        AtomicJson.Write(FileOf(project), board);
    }

    public CompanyBoard? Load(string project)
    {
        try
        {
            var b = JsonSerializer.Deserialize<CompanyBoard>(File.ReadAllText(FileOf(project)));
            return b is { Request: not null, Jobs: not null, Plan: not null, Result: not null, Tests: not null, Skipped: not null } && b.Jobs.All(j => j is { Id: not null, After: not null, Covers: not null, Staff: not null })
                && b.Brief is null or { Goals: not null, Requirements: not null, Assumptions: not null } ? b : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}

/// <summary>Bảng theo dõi trong lúc công ty làm việc. An toàn khi nhiều nhân viên cập nhật cùng lúc.</summary>
sealed class BoardKeeper(string request, Action<CompanyBoard>? publish)
{
    // Tên để phân biệt những người cùng chức vụ đang làm song song. Mọi nhân viên đều là model AI.
    static readonly string[] Names =
    [
        "An", "Bình", "Chi", "Dũng", "Giang", "Hà", "Hải", "Hạnh", "Hiếu", "Hoa", "Hùng", "Hương", "Khánh", "Khoa",
        "Lan", "Linh", "Long", "Mai", "Minh", "My", "Nam", "Nga", "Ngân", "Nghĩa", "Ngọc", "Nhi", "Phong", "Phúc",
        "Phương", "Quân", "Quang", "Quỳnh", "Sơn", "Tâm", "Thảo", "Thắng", "Thành", "Thu", "Thủy", "Tiến", "Toàn", "Trang",
        "Trí", "Trung", "Tú", "Tuấn", "Tùng", "Uyên", "Vân", "Việt", "Vinh", "Vy", "Xuân", "Yến", "Đạt", "Đức"
    ];

    readonly object _lock = new();
    readonly List<Job> _jobs = [];
    readonly List<ProjectDoc> _docs = [];
    readonly HashSet<string> _busy = [];
    readonly DateTimeOffset _started = DateTimeOffset.Now;
    readonly HashSet<CompanyStage> _skipped = [];
    CompanyStage _stage, _reached;
    List<TestCase> _tests = [];
    ProjectBrief? _brief;
    string _plan = "", _result = "";
    int _percent;
    DateTimeOffset? _ended, _paused;

    CompanyBoard? _current;
    public CompanyBoard? Current { get { lock (_lock) return _current; } }

    void Change(Action action)
    {
        // Phát trong khoá để ảnh cũ không bao giờ tới sau ảnh mới.
        lock (_lock)
        {
            action();
            var planned = _jobs.Where(j => j.Planned && j.Id != "G0").ToList();
            var share = planned.Count == 0 ? 0 : planned.Count(j => j.State is JobState.Done or JobState.Failed or JobState.Blocked) / (double)planned.Count;
            _percent = Math.Max(_percent, _stage switch
            {
                CompanyStage.Reception => 1, CompanyStage.Intake => 3, CompanyStage.Planning => 8, CompanyStage.Approval => 12, CompanyStage.Briefing => 14,
                CompanyStage.Design or CompanyStage.DesignReview or CompanyStage.DesignApproval or CompanyStage.Slicing or CompanyStage.Production => 18 + (int)(54 * share),
                CompanyStage.Testing => 75, CompanyStage.Acceptance => 88, CompanyStage.ClientReview => 95, CompanyStage.Delivered => 100, _ => 0
            });
            _current = new(request, _started, _stage, _brief, _plan, _jobs.ToArray(), _percent, _result, _tests, _skipped.ToArray(), _reached, _ended, _paused, _docs.ToArray());
            publish?.Invoke(_current);
        }
    }

    public void Stage(CompanyStage stage) => Change(() => _reached = _stage = stage);
    /// <summary>Những bước mà dự án này không cần, hoặc khách không yêu cầu.</summary>
    public void Skip(params CompanyStage[] stages) => Change(() => { _skipped.Clear(); _skipped.UnionWith(stages); });
    /// <summary>Trả về true nếu công ty vừa chuyển từ mở cửa sang đóng cửa.</summary>
    public bool Pause(DateTimeOffset? until)
    {
        lock (_lock)
        {
            if (_paused == until) return false;
            var opened = _paused == null;
            Change(() => _paused = until);
            return opened;
        }
    }
    public void SetTests(List<TestCase> tests) => Change(() => _tests = tests);
    public void SetResult(string result) => Change(() => _result = result);
    public void SetBrief(ProjectBrief brief) => Change(() => _brief = brief);
    /// <summary>Thêm tài liệu, hoặc phiên bản mới của tài liệu cùng tên.</summary>
    public void Write(string title, string by, string text, string change = "") => Change(() =>
    {
        var last = _docs.LastOrDefault(d => d.Title == title);
        if (last?.Text != text) _docs.Add(new(title, by, (last?.Version ?? 0) + 1, text, change, DateTimeOffset.Now));
    });
    public void SetPlan(string plan) => Change(() => _plan = plan);

    public void ReplacePlanned(IEnumerable<Job> jobs) => Change(() => { _jobs.RemoveAll(j => j is { Planned: true, State: JobState.Waiting }); _jobs.AddRange(jobs); });
    public void Add(Job job) => Change(() => _jobs.Add(job));

    public void Update(string id, Func<Job, Job> change) => Change(() =>
    {
        var i = _jobs.FindIndex(j => j.Id == id);
        if (i >= 0) _jobs[i] = change(_jobs[i]);
    });

    /// <summary>Người đang rảnh của chức vụ này. Cùng chức vụ nhiều người thì mỗi người một tên.</summary>
    public string Hire(int staffIndex, int roles, string? prefer = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(prefer) && _busy.Add(prefer)) return prefer;
            for (var n = 0; ; n++)
            {
                var i = staffIndex + n * roles;
                var name = Names[i % Names.Length] + (i < Names.Length ? "" : " " + (i / Names.Length + 1));
                if (_busy.Add(name)) return name;
            }
        }
    }

    public void Release(string person) { lock (_lock) _busy.Remove(person); }

    public void Judge(IReadOnlyDictionary<string, (bool Ok, string Note)> checks, bool accepted) => Change(() =>
    {
        if (_brief == null) return;
        _brief = _brief with
        {
            Requirements = _brief.Requirements.Select(r => checks.TryGetValue(r.Id, out var c) ? r with { Met = c.Ok, Note = c.Note }
                : accepted ? r with { Met = true } : r).ToList()
        };
    });

    public void Finish(bool delivered, string result) => Change(() =>
    {
        _stage = delivered ? CompanyStage.Delivered : CompanyStage.Stopped;
        _result = result;
        _paused = null;
        _ended = DateTimeOffset.Now;
        for (var i = 0; i < _jobs.Count; i++)
            if (_jobs[i].Active || _jobs[i].State == JobState.Waiting) _jobs[i] = _jobs[i] with { State = JobState.Canceled, Activity = "" };
    });
}
