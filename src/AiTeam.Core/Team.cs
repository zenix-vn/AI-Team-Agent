using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

public enum TeamMode { Company, AskAll, Single }

/// <summary>Builder, Level null nghĩa là để app tự chọn (chỉ dùng ngoài chế độ công ty). Models là model người dùng ép dùng cho từng AI.
/// MaxParallel: số nhân viên làm cùng lúc. Leaves: sổ nghỉ dùng chung giữa các lượt. Dossier: mô tả dự án từ lần trước, nếu có.
/// Handbook: kinh nghiệm của công ty, đưa vào lời giao việc. Improve: xong dự án thì họp rút kinh nghiệm và tự sửa.</summary>
public record TeamOptions(
    TeamMode Mode,
    AgentKind? Builder,
    IReadOnlyList<AgentKind> Available,
    int MaxFixRounds,
    IReadOnlyDictionary<AgentKind, string> Models,
    Level? Level = null,
    ModelCatalog? Catalog = null,
    int MaxParallel = 4,
    string? Dossier = null,
    LeaveBook? Leaves = null,
    Handbook? Handbook = null,
    bool Improve = true);

/// <summary>Approved: mọi reviewer trả lời được đều đạt. NotApproved: hết vòng sửa mà còn góp ý. NotReviewed: không có ai review.</summary>
public enum Outcome { Answered, Approved, NotApproved, NotReviewed, Failed }

/// <summary>NextBrief: chỉ đạo của giám đốc còn chưa làm khi hết vòng sửa.</summary>
public record TeamResult(Outcome Outcome, string Summary, double? EstimatedUsd = null, string? NextBrief = null);

public enum StepState { Running, Completed, Failed, Canceled }
public record StepProgress(int Id, string Step, AgentKind Agent, string Model, StepState State, TimeSpan Duration, double? Usd);

public partial class TeamRunner(IAgentRunner runner, Action<AgentKind, AgentEvent> onAgent, Action<string, string> onStage,
    Action<StepProgress>? onProgress = null, Action<CompanyBoard>? onBoard = null, Action<string, AgentEvent>? onWork = null,
    Func<CompanyBoard, CancellationToken, Task<string?>>? onApproval = null)
{
    public const string Pass = "KET_LUAN: DAT";
    public const string Fix = "KET_LUAN: CAN_SUA";
    const int MaxDiffChars = 60000;
    const string Vi = "Trả lời bằng tiếng Việt, ngắn gọn, cụ thể.";

    record Bill(string Step, AgentKind Agent, Pick Pick, Usage Usage, double? Usd);
    record Answer(AgentKind Agent, Pick Pick, AgentResult Result);

    int _nextId;
    public double? EstimatedUsd
    {
        get { lock (_bills) return _bills.Any(b => b.Usd.HasValue) ? _bills.Sum(b => b.Usd ?? 0) : null; }
    }

    readonly List<Bill> _bills = [];

    public static bool IsApproved(string review)
    {
        var last = review.Split('\n').Select(l => l.Trim(' ', '*', '`', '#', '.', '\r'))
            .LastOrDefault(l => l.StartsWith("KET_LUAN", StringComparison.OrdinalIgnoreCase));
        return last != null && last.Replace(" ", "").Equals("KET_LUAN:DAT", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"DO_KHO:\s*(DE|VUA|KHO)\b")]
    private static partial Regex LevelRegex();

    public static Level? ParseLevel(string text) => LevelRegex().Matches(text).LastOrDefault()?.Groups[1].Value switch
    {
        "DE" => Level.Easy, "VUA" => Level.Medium, "KHO" => Level.Hard, _ => null
    };

    public static string LevelName(Level l) => l switch { Level.Easy => "Dễ", Level.Medium => "Vừa", _ => "Khó" };

    public async Task<TeamResult> RunAsync(string task, Workspace ws, TeamOptions o, CancellationToken ct)
    {
        lock (_bills) _bills.Clear();
        if (o.Available.Count == 0) return new(Outcome.Failed, "Chưa có AI nào sẵn sàng.");
        o = o with { Catalog = o.Catalog ?? ModelCatalog.Default(), Leaves = o.Leaves ?? new() };
        // App chỉ đưa vào Available những AI đã đăng nhập, nên ai nghỉ vì mất đăng nhập thì cho thử lại.
        foreach (var a in o.Available) o.Leaves.Recall(a, LeaveReason.SignedOut);
        try
        {
            TeamResult r;
            if (o.Mode == TeamMode.Company) r = await CompanyAsync(task, ws, o, ct);
            else
            {
                var level = o.Level ?? await TriageAsync(task, ws, o, ct);
                r = o.Mode == TeamMode.AskAll ? await AskAllAsync(task, ws, o, level, ct) : await SingleAsync(task, ws, o, level, ct);
            }
            return r with { Summary = r.Summary + CostSuffix(), EstimatedUsd = EstimatedUsd };
        }
        finally { ReportCost(); }
    }

    static string Money(double v) => "$" + v.ToString(v < 0.1 ? "0.0000" : "0.00", CultureInfo.InvariantCulture);

    string CostSuffix()
    {
        lock (_bills) return _bills.Any(b => b.Usd != null) ? $" Ước tính {Money(_bills.Sum(b => b.Usd ?? 0))} theo giá API." : "";
    }

    void ReportCost()
    {
        lock (_bills)
        {
            if (_bills.Count == 0) return;
            var sb = new StringBuilder();
            foreach (var b in _bills)
                sb.AppendLine($"{b.Step}: {CliLocator.Name(b.Agent)}, {b.Pick}: {(b.Usd == null ? "không rõ giá" : Money(b.Usd.Value))}" +
                    $" · {b.Usage.Input + b.Usage.Cached:N0} token vào ({b.Usage.Cached:N0} từ cache), {b.Usage.Output:N0} ra");
            sb.Append($"Tổng: {Money(_bills.Sum(b => b.Usd ?? 0))}. Đây là quy đổi theo giá API để so sánh; bạn dùng gói thuê bao nên phần này trừ vào hạn mức.");
            onStage("Chi phí", sb.ToString());
        }
    }

    static Pick PickFor(AgentKind k, Role role, Level level, TeamOptions o) =>
        o.Models.TryGetValue(k, out var forced) && !string.IsNullOrWhiteSpace(forced) ? new Pick(forced, null) : o.Catalog!.Choose(k, role, level);

    static string Who(AgentKind k, Pick p) => $"{CliLocator.Name(k)} · {p}";

    /// <summary>Đổi link file tuyệt đối trong Markdown thành tên:dòng cho dễ đọc.</summary>
    public static string ShortLinks(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\((?:file:///|/?[A-Za-z]:[\\/])[^)#]*(?:#L(\d+)[^)]*)?\)", m => m.Groups[1].Value + (m.Groups[2].Success ? ":" + m.Groups[2].Value : ""));

    async Task<Answer> Call(string step, AgentKind k, Pick pick, string prompt, Workspace ws, Access access, TeamOptions o,
        CancellationToken ct, string? session = null, Action<AgentEvent>? onEvent = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var start = new StepProgress(Interlocked.Increment(ref _nextId), step, k, pick.ToString(), StepState.Running, TimeSpan.Zero, null);
        var state = StepState.Failed;
        double? cost = null;
        onProgress?.Invoke(start);
        try
        {
            var r = await runner.RunAsync(k, new(prompt, ws.WorkDir, access, pick.Model, session, pick.Effort), e => { onAgent(k, e); onEvent?.Invoke(e); }, ct);
            if (r.Usage != Usage.Zero)
            {
                cost = o.Catalog!.Cost(k, pick, r.Usage);
                lock (_bills) _bills.Add(new(step, k, pick, r.Usage, cost));
            }
            if (r.Ok) state = StepState.Completed;
            if (o.Leaves!.Note(k, pick.Model, r) is { } leave)
            {
                var who = o.Mode == TeamMode.Company ? o.Catalog!.Staff.Where(s => s.Agent == k && o.Leaves.Of(k, PickFor(s, o).Model) != null).Select(s => s.Title).ToList() : [];
                onStage($"Thông báo nghỉ: {LeaveBook.Who(leave)}",
                    $"Lý do: {LeaveBook.Why(leave.Reason)}. Dự kiến: {o.Leaves.When(leave)}." +
                    (who.Count == 0 ? "" : $"\nNhân viên nghỉ theo: {string.Join(", ", who)}.") + (leave.Detail == "" ? "" : "\n" + leave.Detail));
            }
            return new(k, pick, r with { Text = ShortLinks(r.Text) });
        }
        catch (OperationCanceledException) { state = StepState.Canceled; throw; }
        finally { onProgress?.Invoke(start with { State = state, Duration = watch.Elapsed, Usd = cost }); }
    }

    async Task<List<Answer>> ParallelAsync(string step, IEnumerable<AgentKind> agents, Role role, Level level, string prompt,
        Workspace ws, TeamOptions o, CancellationToken ct)
    {
        var jobs = agents.Select(a => (Agent: a, Pick: PickFor(a, role, level, o))).Where(j => AtWork(j.Agent, j.Pick, o)).ToList();
        if (jobs.Count == 0) return [];
        onStage(step, string.Join("\n", jobs.Select(j => Who(j.Agent, j.Pick))));
        var before = await ws.DiffAsync();
        var done = await Task.WhenAll(jobs.Select(j => Call(step, j.Agent, j.Pick, prompt, ws, Access.ReadOnly, o, ct)));
        foreach (var x in done.Where(x => !x.Result.Ok)) onStage($"{CliLocator.Name(x.Agent)} gặp lỗi", x.Result.Error ?? "");
        await WarnIfChanged(ws, before);
        return done.Where(x => x.Result.Ok).ToList();
    }

    bool AtWork(AgentKind a, Pick pick, TeamOptions o)
    {
        if (o.Leaves!.Of(a, pick.Model) is not { } leave) return true;
        onStage($"{CliLocator.Name(a)} đang nghỉ", $"{LeaveBook.Why(leave.Reason)}, {o.Leaves.When(leave)}. Đã đăng nhập lại hoặc có thêm hạn mức thì bấm \"Gọi đi làm lại\" ở trang Nhân sự.");
        return false;
    }

    async Task WarnIfChanged(Workspace ws, string before)
    {
        if (ws.Isolated && await ws.DiffAsync() != before)
            onStage("Cảnh báo", "Có AI đã sửa file dù chỉ được giao đọc. Hãy xem kỹ tab Thay đổi trước khi gộp.");
    }

    /// <summary>Thử lần lượt; AI nào lỗi (hết hạn mức, mất mạng...) thì giao cho AI kế tiếp.</summary>
    async Task<Answer?> FirstWorkingAsync(string step, IEnumerable<AgentKind> agents, Role role, Level level, string prompt,
        Workspace ws, Access access, TeamOptions o, CancellationToken ct)
    {
        var before = access == Access.ReadOnly ? await ws.DiffAsync() : "";
        foreach (var a in agents)
        {
            var pick = PickFor(a, role, level, o);
            if (!AtWork(a, pick, o)) continue;
            onStage(step, "Giao cho " + Who(a, pick));
            var r = await Call(step, a, pick, prompt, ws, access, o, ct);
            if (access == Access.ReadOnly) await WarnIfChanged(ws, before);
            if (r.Result.Ok) return r;
            onStage($"{CliLocator.Name(a)} gặp lỗi, chuyển cho AI khác", r.Result.Error ?? "");
        }
        return null;
    }

    static IEnumerable<AgentKind> Order(Role role, AgentKind? pinned, TeamOptions o) =>
        o.Catalog!.Ordered(role, o.Available).OrderBy(a => a == pinned ? 0 : 1);

    async Task<Level> TriageAsync(string task, Workspace ws, TeamOptions o, CancellationToken ct)
    {
        var r = await FirstWorkingAsync("Đánh giá độ khó", Order(Role.Triage, null, o), Role.Triage, Level.Easy,
            "Đánh giá độ khó của yêu cầu dưới đây đối với project trong thư mục hiện tại. KHÔNG thực hiện yêu cầu. Đọc tối đa 3 file nếu thật cần.\n" +
            "- DE: sửa nhỏ, rõ ràng, một hai file, hoặc câu hỏi tra cứu.\n" +
            "- VUA: tính năng hoặc lỗi thông thường, vài file.\n" +
            "- KHO: thiết kế lại, nhiều phần liên quan, lỗi chưa rõ nguyên nhân, hoặc đụng tới bảo mật, đăng nhập, thanh toán, " +
            "dữ liệu có thể mất, chạy song song, phần cứng.\n" +
            "Phân vân giữa hai mức thì chọn mức cao hơn.\n" +
            "Trả lời một câu lý do bằng tiếng Việt, rồi dòng cuối đúng một trong ba: \"DO_KHO: DE\", \"DO_KHO: VUA\", \"DO_KHO: KHO\".\n\n" +
            $"YÊU CẦU:\n{task}", ws, Access.ReadOnly, o, ct);
        var level = r == null ? null : ParseLevel(r.Result.Text);
        onStage("Độ khó: " + LevelName(level ?? Level.Medium),
            level == null ? "Không đánh giá được nên dùng mức Vừa." : LevelRegex().Replace(r!.Result.Text, "").Trim());
        return level ?? Level.Medium;
    }

    async Task<TeamResult> AskAllAsync(string task, Workspace ws, TeamOptions o, Level level, CancellationToken ct)
    {
        var all = await ParallelAsync("Hỏi cả nhóm", o.Available, Role.Review, level, $"{task}\n\nChỉ đọc, không sửa file. {Vi}", ws, o, ct);
        foreach (var x in all) onStage($"{CliLocator.Name(x.Agent)} trả lời", x.Result.Text);
        return all.Count > 0 ? new(Outcome.Answered, "Đã có câu trả lời.") : new(Outcome.Failed, "Không AI nào trả lời được.");
    }

    async Task<TeamResult> SingleAsync(string task, Workspace ws, TeamOptions o, Level level, CancellationToken ct)
    {
        // Người dùng chỉ đích danh AI nào thì không tự chuyển sang AI khác.
        var agents = o.Builder is { } b ? [b] : Order(Role.Build, null, o);
        var r = await FirstWorkingAsync("Một AI làm", agents, Role.Build, level, $"{task}\n\n{Vi}", ws, Access.Write, o, ct);
        if (r == null) return new(Outcome.Failed, "AI không hoàn thành được.");
        onStage($"{CliLocator.Name(r.Agent)} báo cáo", r.Result.Text);
        return new(Outcome.NotReviewed, "Đã làm xong, chưa có AI khác review.");
    }
}
