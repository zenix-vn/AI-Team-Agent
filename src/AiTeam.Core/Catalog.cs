using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiTeam.Core;

public enum Role { Triage, Build, Review }

public enum Level { Easy, Medium, Hard }

/// <summary>Model null nghĩa là để CLI dùng model mặc định.</summary>
public record Pick(string? Model, string? Effort)
{
    public override string ToString() => Model == null ? "model mặc định" : Effort == null ? Model : $"{Model} ({Effort})";
}

/// <summary>Giá USD cho 1 triệu token theo bảng giá API công khai, dùng để so sánh và ước tính.</summary>
public record ModelInfo(AgentKind Agent, string Id, double Input, double Cached, double Output, string Strength);

/// <summary>Input không gồm phần đọc từ cache. Usd có giá trị khi chính CLI báo chi phí.</summary>
public record Usage(long Input, long Cached, long Output, double? Usd)
{
    public static readonly Usage Zero = new(0, 0, 0, null);
    static double? Add(double? a, double? b) => a == null && b == null ? null : (a ?? 0) + (b ?? 0);
    public static Usage operator +(Usage a, Usage b) => new(a.Input + b.Input, a.Cached + b.Cached, a.Output + b.Output, Add(a.Usd, b.Usd));
    public static Usage operator -(Usage a, Usage b) => new(
        Math.Max(0, a.Input - b.Input), Math.Max(0, a.Cached - b.Cached), Math.Max(0, a.Output - b.Output),
        a.Usd == null ? null : Math.Max(0, a.Usd.Value - (b.Usd ?? 0)));
}

/// <summary>
/// Một chức vụ của công ty; nhiều người cùng chức vụ có thể làm song song. Backup: ai làm thay khi người này không làm được. EscalateTo: ai nhận việc khi review chưa đạt.
/// </summary>
public record Staff(string Id, string Title, AgentKind Agent, string Model, string Effort, string Duties,
    bool CanWrite, bool CanReview, string[] Backup, string? EscalateTo = null, string Dept = "")
{
    [JsonIgnore] public Pick Pick => new(Model, Effort);
}

/// <summary>Nhân sự (chế độ công ty) và bảng chọn model theo độ khó (hai chế độ còn lại, mỗi ô ghi "model:effort" theo thứ tự Dễ, Vừa, Khó).</summary>
public class ModelCatalog
{
    [JsonPropertyName("_ghi_chu")]
    public string Note { get; set; } =
        "Staff: nhân sự của công ty, người đầu tiên là giám đốc. Routes: model:effort theo thứ tự Dễ, Vừa, Khó cho chế độ hỏi cả nhóm và một AI làm. Giá: USD / 1 triệu token. Xoá file này để về mặc định.";
    public List<Staff> Staff { get; set; } = [];
    public Dictionary<Role, List<AgentKind>> Order { get; set; } = [];
    public Dictionary<AgentKind, Dictionary<Role, List<string>>> Routes { get; set; } = [];
    public List<ModelInfo> Models { get; set; } = [];

    /// <summary>Tên model mà CLI báo là dùng được. Không có mục nghĩa là chưa biết, khi đó cứ dùng theo bảng.</summary>
    [JsonIgnore] public Dictionary<AgentKind, HashSet<string>> Available { get; } = [];

    public static ModelCatalog Default() => new()
    {
        Staff =
        [
            new("director", "Giám đốc kỹ thuật", AgentKind.Claude, "opus", "medium",
                "Thiết kế giải pháp, chia việc cho các phòng, nghiệm thu", false, false, ["senior_dev", "qa_lead"], null, "Ban giám đốc"),
            new("analyst", "Chuyên viên phân tích yêu cầu", AgentKind.Claude, "sonnet", "medium",
                "Tiếp nhận yêu cầu của chủ đầu tư, viết mô tả dự án và tiêu chí nghiệm thu", false, false, ["senior_dev", "qa_lead"], null, "Phòng Phân tích"),
            new("tech_lead", "Kỹ sư trưởng", AgentKind.Codex, "gpt-6.3-astra", "medium",
                "Phần khó nhất, lỗi mà người khác không sửa được. Đắt nhất công ty, chỉ dùng khi thật cần", true, false, ["dev2", "qa_lead"], null, "Phòng Kỹ thuật"),
            new("senior_dev", "Kỹ sư cao cấp", AgentKind.Codex, "gpt-6.2-sol", "high",
                "Tính năng nhiều phần liên quan, sửa lỗi khó, tái cấu trúc", true, true, ["dev2", "qa_lead"], "tech_lead", "Phòng Kỹ thuật"),
            new("dev", "Kỹ sư phần mềm", AgentKind.Codex, "gpt-6.2-sol", "medium",
                "Tính năng và lỗi thông thường", true, true, ["dev2", "qa"], "senior_dev", "Phòng Kỹ thuật"),
            new("dev2", "Kỹ sư phần mềm 2", AgentKind.Claude, "sonnet", "medium",
                "Như Kỹ sư phần mềm, nhưng dùng hạn mức Claude; cũng review được", true, true, ["dev", "qa"], "senior_dev", "Phòng Kỹ thuật"),
            new("junior_dev", "Lập trình viên", AgentKind.Codex, "gpt-6-luna", "high",
                "Sửa nhỏ, phạm vi hẹp, mô tả rõ ràng. Rất rẻ", true, false, ["secretary", "qa"], "dev", "Phòng Kỹ thuật"),
            new("designer", "Thiết kế giao diện", AgentKind.Codex, "gpt-6.1-terra", "medium",
                "Vẽ bản thiết kế hoàn chỉnh cho từng màn hình, bố cục, màu, chữ, nội dung hiển thị, logo và icon SVG", true, false, ["dev2", "qa"], "dev", "Phòng Thiết kế"),
            new("artist", "Họa sĩ đồ họa", AgentKind.Codex, "gpt-6-luna", "high",
                "Tạo ảnh PNG: minh hoạ, ảnh nền, ảnh sản phẩm. Chỉ người này tạo được ảnh", true, false, [], null, "Phòng Thiết kế"),
            new("cutter", "Nhân viên cắt giao diện", AgentKind.Codex, "gpt-6.2-sol", "medium",
                "Cắt bản thiết kế đã duyệt thành asset (ảnh, icon, biến màu và chữ) rồi dựng mockup tĩnh cho kỹ sư dùng lại", true, false, ["dev2", "qa"], "senior_dev", "Phòng Thiết kế"),
            new("researcher", "Chuyên viên nghiên cứu", AgentKind.Gemini, "gemini-helium", "low",
                "Chỉ đọc: khảo sát nhiều file, tóm tắt code cho người khác", false, false, ["secretary", "junior_dev"], null, "Phòng Phân tích"),
            new("tester", "Kiểm thử viên", AgentKind.Gemini, "gemini-helium", "medium",
                "Viết ca kiểm thử theo tiêu chí nghiệm thu và chạy thử sản phẩm. Công ty tự gọi, không cần giao việc", true, false, ["dev2", "dev"], null, "Phòng Kiểm định"),
            new("qa", "Nhân viên kiểm định", AgentKind.Gemini, "gemini-helium", "medium",
                "Review việc nhỏ và vừa", true, true, ["dev2", "dev"], "senior_dev", "Phòng Kiểm định"),
            new("qa_lead", "Trưởng phòng kiểm định", AgentKind.Gemini, "gemini-4-neon", "medium",
                "Review việc khó: bảo mật, dữ liệu, chạy song song", true, true, ["dev2", "senior_dev"], "tech_lead", "Phòng Kiểm định"),
            new("secretary", "Biên tập tài liệu", AgentKind.Claude, "haiku", "medium",
                "README, hướng dẫn, ghi chú thay đổi, sửa chữ. Rất rẻ", true, false, ["junior_dev", "qa"], "dev", "Phòng Tài liệu")
        ],
        Order = new()
        {
            [Role.Triage] = [AgentKind.Claude, AgentKind.Codex, AgentKind.Gemini],
            [Role.Build] = [AgentKind.Codex, AgentKind.Claude, AgentKind.Gemini],
            [Role.Review] = [AgentKind.Gemini, AgentKind.Claude, AgentKind.Codex]
        },
        Routes = new()
        {
            [AgentKind.Claude] = new()
            {
                [Role.Triage] = ["haiku:low"],
                [Role.Build] = ["haiku:high", "sonnet:medium", "opus:medium"],
                [Role.Review] = ["haiku:medium", "sonnet:medium", "opus:medium"]
            },
            [AgentKind.Codex] = new()
            {
                [Role.Triage] = ["gpt-6-luna:low"],
                [Role.Build] = ["gpt-6-luna:high", "gpt-6.2-sol:medium", "gpt-6.2-sol:high"],
                [Role.Review] = ["gpt-6-luna:high", "gpt-6.2-sol:low", "gpt-6.2-sol:high"]
            },
            [AgentKind.Gemini] = new()
            {
                [Role.Triage] = ["gemini-helium:low"],
                [Role.Build] = ["gemini-helium:low", "gemini-helium:medium", "gemini-4-neon:medium"],
                [Role.Review] = ["gemini-helium:low", "gemini-helium:medium", "gemini-4-neon:medium"]
            }
        },
        Models =
        [
            new(AgentKind.Claude, "haiku", 0.10, 0.01, 0.50, "Rất rẻ và nhanh: phân loại, việc nhỏ rõ ràng"),
            new(AgentKind.Claude, "sonnet", 2, 0.10, 10, "Cân bằng: kế hoạch và code hằng ngày"),
            new(AgentKind.Claude, "opus", 4, 0.20, 20, "Suy luận sâu: thiết kế, việc khó, review kỹ"),
            new(AgentKind.Codex, "gpt-6-luna", 0.10, 0.01, 0.50, "Rẻ nhất của Codex: sửa nhỏ, phạm vi hẹp"),
            new(AgentKind.Codex, "gpt-6.1-terra", 1, 0.05, 5, "Hình ảnh, giao diện, viết văn bản"),
            new(AgentKind.Codex, "gpt-6.2-sol", 2, 0.10, 10, "Model chính để sửa code hằng ngày"),
            new(AgentKind.Codex, "gpt-6.3-astra", 8, 0.40, 40, "Mạnh nhất, đắt nhất: chỉ dùng khi model khác chưa đạt"),
            new(AgentKind.Gemini, "gemini-helium", 1.5, 0.075, 7.5, "Nhanh, việc nhiều và song song"),
            new(AgentKind.Gemini, "gemini-4-hydrogen", 1.5, 0.075, 7.5, "Đời trước của Helium, cùng giá"),
            new(AgentKind.Gemini, "gemini-4-neon", 3, 0.15, 15, "Việc khó: chất lượng gần Carbon, nhanh và rẻ hơn"),
            new(AgentKind.Gemini, "gemini-4-carbon", 4, 0.20, 20, "Suy luận nặng, chậm")
        ]
    };

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Đọc bảng do người dùng sửa. Phần nào thiếu thì lấy mặc định. Ném JsonException nếu file hỏng.</summary>
    public static ModelCatalog FromJson(string text)
    {
        var c = JsonSerializer.Deserialize<ModelCatalog>(text, Json) ?? throw new JsonException("File rỗng");
        if (c.Staff == null || c.Models == null || c.Order == null || c.Routes == null ||
            c.Order.Values.Any(x => x == null) ||
            c.Routes.Values.Any(x => x == null || x.Values.Any(l => l == null || l.Any(string.IsNullOrWhiteSpace))))
            throw new JsonException("Danh sách nhân sự, model và tuyến chọn AI không được null hoặc chứa ô trống.");
        if (c.Models.Any(m => string.IsNullOrWhiteSpace(m?.Id)))
            throw new JsonException("Mỗi model cần có Id.");
        if (c.Models.GroupBy(m => (m.Agent, m.Id.ToUpperInvariant())).Any(g => g.Count() > 1))
            throw new JsonException("Trùng Id model trong cùng một AI.");
        var d = Default();
        if (c.Staff.Count == 0) c.Staff = d.Staff;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < c.Staff.Count; i++)
        {
            var s = c.Staff[i];
            if (string.IsNullOrWhiteSpace(s?.Id)) throw new JsonException($"Nhân sự thứ {i + 1} thiếu Id.");
            if (!ids.Add(s.Id.Trim())) throw new JsonException($"Trùng Id nhân sự: {s.Id}.");
            c.Staff[i] = s with { Id = s.Id.Trim(), Backup = s.Backup ?? [], Title = s.Title ?? s.Id,
                Model = s.Model ?? "", Effort = s.Effort ?? "", Duties = s.Duties ?? "", Dept = s.Dept ?? "" };
        }
        Modernize(c, d);
        if (!c.Staff.Skip(1).Any(s => s.CanWrite))
            throw new JsonException("Cần ít nhất một nhân viên ngoài giám đốc có quyền sửa file (CanWrite).");
        foreach (var (r, o) in d.Order) c.Order.TryAdd(r, o);
        foreach (var (a, roles) in d.Routes)
        {
            if (!c.Routes.TryGetValue(a, out var mine)) { c.Routes[a] = roles; continue; }
            foreach (var (r, list) in roles) if (!mine.TryGetValue(r, out var l) || l.Count == 0) mine[r] = list;
        }
        if (c.Models.Count == 0) c.Models = d.Models;
        return c;
    }

    // Bảng lưu từ bản cũ chưa có phòng ban: điền phòng theo Id, bổ sung chức vụ mới, giữ nguyên model người dùng đã chọn.
    static void Modernize(ModelCatalog c, ModelCatalog d)
    {
        var old = c.Staff.All(s => s.Dept == "");
        if (old && c.Staff.Count(s => d.Find(s.Id) != null) >= 8)
        {
            Dictionary<string, string> renamed = new()
            {
                ["Giám đốc dự án"] = "director", ["Chuyên viên giao diện và nội dung"] = "designer", ["Thư ký"] = "secretary"
            };
            c.Staff = c.Staff.Select(s => renamed.GetValueOrDefault(s.Title) == s.Id && d.Find(s.Id) is { } now ? s with { Title = now.Title, Duties = now.Duties } : s)
                .Concat(d.Staff.Where(s => c.Find(s.Id) == null)).ToList();
        }
        for (var i = 0; i < c.Staff.Count; i++)
            if (c.Staff[i] is { Dept: "" } s)
                c.Staff[i] = s with { Dept = d.Find(s.Id)?.Dept ?? (i == 0 ? "Ban giám đốc" : s.CanWrite ? "Phòng Kỹ thuật" : s.CanReview ? "Phòng Kiểm định" : "Phòng Phân tích") };
    }

    public Pick Choose(AgentKind agent, Role role, Level level)
    {
        var list = Routes[agent][role];
        var cell = list[Math.Min((int)level, list.Count - 1)];
        var i = cell.LastIndexOf(':');
        return Usable(agent, i < 0 ? new Pick(cell, null) : new Pick(cell[..i], cell[(i + 1)..]));
    }

    /// <summary>Model không còn trong danh sách của CLI thì để CLI tự chọn.</summary>
    public Pick Usable(AgentKind agent, Pick pick) => IsAvailable(agent, pick) ? pick : new Pick(null, null);

    /// <summary>Đổi mọi vị trí đang dùng một model sang model khác. Chỉ đổi người giữ vị trí; nhiệm vụ, quyền và người làm thay giữ nguyên. Trả về các vị trí đã đổi.</summary>
    public List<Staff> Replace(AgentKind agent, string? model, AgentKind toAgent, string toModel)
    {
        var changed = new List<Staff>();
        for (var i = 0; i < Staff.Count; i++)
        {
            var s = Staff[i];
            // Chỉ Codex tạo được ảnh nên họa sĩ không sang hãng khác.
            if (s.Agent != agent || model != null && s.Model != model || s.Id == "artist" && toAgent != AgentKind.Codex) continue;
            var effort = new[] { s.Effort, "medium", "high", "low" }.FirstOrDefault(x => Usable(toAgent, new(toModel, x)).Model != null) ?? s.Effort;
            if (s.Agent == toAgent && s.Model == toModel) continue;
            Staff[i] = s with { Agent = toAgent, Model = toModel, Effort = effort };
            changed.Add(Staff[i]);
        }
        return changed;
    }

    public Staff? Find(string? id) => Staff.FirstOrDefault(s => s.Id.Equals(id?.Trim(), StringComparison.OrdinalIgnoreCase));

    bool IsAvailable(AgentKind agent, Pick p) =>
        !Available.TryGetValue(agent, out var known) || known.Count == 0 || known.Contains(CliRunner.ModelArg(agent, p.Model!, p.Effort));

    public IEnumerable<AgentKind> Ordered(Role role, IEnumerable<AgentKind> agents)
    {
        var o = Order[role];
        return agents.OrderBy(a => o.IndexOf(a) is var i && i < 0 ? int.MaxValue : i);
    }

    /// <summary>Ước tính USD theo giá API. null nếu không biết giá.</summary>
    public double? Cost(AgentKind agent, Pick pick, Usage u)
    {
        if (u.Usd != null) return u.Usd;
        var m = Models.Where(x => x.Agent == agent && pick.Model != null && pick.Model.StartsWith(x.Id)).MaxBy(x => x.Id.Length);
        return m == null ? null : (u.Input * m.Input + u.Cached * m.Cached + u.Output * m.Output) / 1e6;
    }

    /// <summary>Hỏi CLI xem tài khoản dùng được model nào. Claude dùng tên gọi chung nên không cần.</summary>
    public static async Task<HashSet<string>?> DetectAsync(AgentKind agent, string exe)
    {
        try
        {
            if (agent == AgentKind.Codex)
            {
                var home = Environment.GetEnvironmentVariable("CODEX_HOME")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(home, "models_cache.json")));
                return doc.RootElement.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("slug").GetString()!).ToHashSet();
            }
            if (agent == AgentKind.Gemini)
            {
                var (code, text) = await CliRunner.CaptureAsync(exe, ["models"], TimeSpan.FromSeconds(20));
                return code != 0 ? null : text.Split('\n').Where(l => l.Contains('\t')).Select(l => l.Split('\t')[0].Trim()).ToHashSet();
            }
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException
                                      or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        return null;
    }
}
