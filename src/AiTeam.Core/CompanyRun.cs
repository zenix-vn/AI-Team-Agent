namespace AiTeam.Core;

public partial class TeamRunner
{
    /// <summary>
    /// Một dự án đi qua công ty, theo các bước của CompanyStage. Bước nào chưa đạt, hoặc khách góp ý, thì quay lại phân tích, bổ sung tài liệu, sửa rồi trình lại.
    /// </summary>
    sealed class CompanyRun(TeamRunner team, BoardKeeper board, string task, Workspace ws, TeamOptions o, CancellationToken ct)
    {
        sealed class Desk
        {
            public required Workspace Space;
            public required Staff Staff;
            public required string Person;
            public Answer? Last;
            public bool Joined, Writes, Taken;
        }

        /// <summary>Người cũ làm tiếp phiên cũ thì rẻ vì còn cache; Prompt ngắn hơn vì họ đã biết bối cảnh.</summary>
        record Resume(Desk Desk, string Prompt);

        // Chờ người đi làm lại tối đa bao lâu: khi cả công ty nghỉ, và khi chỉ thiếu người của một việc.
        static readonly TimeSpan ClosedWait = TimeSpan.FromHours(6), ShortWait = TimeSpan.FromMinutes(30);

        readonly ModelCatalog _catalog = o.Catalog!;
        readonly LeaveBook _leaves = o.Leaves!;
        readonly List<Workspace> _open = [];
        readonly Dictionary<string, Desk> _desks = [];
        readonly List<(WorkItem Item, string Text)> _reports = [];
        readonly List<Staff> _writers = [];
        readonly List<WorkItem> _unfinished = [];
        // Mỗi lúc chỉ một người ghép vào bản chung, kể cả khi phải dừng lại hợp nhất xung đột.
        readonly SemaphoreSlim _joining = new(1, 1);
        string _request = "", _design = "";
        int _fixRound, _checkRound, _designRound;
        bool _slicing;
        // Tài liệu của các phòng chuyên môn, đưa cho đúng người cần: giao diện, kỹ thuật, kiểm thử.
        string _uiPaper = "", _techPaper = "", _testPaper = "";
        Intake? _intake;
        // Khách đổi yêu cầu lúc duyệt giao diện thì phần cắt giao diện và lập trình phải chia lại.
        bool _replan;
        // Câu trả lời gần nhất của giám đốc, và của người tạm quyền khi giám đốc nghỉ.
        readonly Dictionary<string, Answer> _led = [];
        string _acting = "";
        (Staff Staff, Answer Answer, string Person)? _analystAnswer;
        // Cho cuộc họp rút kinh nghiệm cuối dự án.
        readonly List<string> _feedback = [];
        Level _level = Level.Medium;

        string NextId(string prefix) => prefix + (board.Current!.Jobs.Count(j => j.Id.StartsWith(prefix, StringComparison.Ordinal)) + 1);

        public async Task<TeamResult> RunAsync()
        {
            _request = task;
            if (o.Handbook?.Settle(_catalog.Staff.Where(s => o.Available.Contains(s.Agent)).Select(s => (s, PickFor(s, o)))) is { Count: > 0 } taken)
                team.Say("Bàn giao vị trí", string.Join("\n", taken.Select(p => $"- {_catalog.Find(p.Staff)?.Title}: {CliLocator.Name(p.Agent)} {p.Model} tiếp quản từ {p.Before}")) + "\nQuy trình và kinh nghiệm của công ty giữ nguyên, người mới đọc sổ tay rồi làm tiếp.");
            if (ws.Isolated) await ws.CloseDesksAsync();
            WorkPlan plan;
            if (ws.Unresolved.Count > 0)
            {
                var staff = _catalog.Find("senior_dev") ?? Fallback;
                var merge = new WorkItem("G0", staff.Id, $"Hợp nhất {ws.Unresolved.Count} file với bản mới của project", Workspace.MergePrompt(ws.Unresolved, ws.Request), false, [], []);
                board.Stage(CompanyStage.Production);
                team.Say("Hợp nhất trước khi làm tiếp", string.Join("\n", ws.Unresolved));
                await ProduceAsync([merge]);
                if (_unfinished.Count > 0) return new(Outcome.Failed, "Chưa hợp nhất được với bản mới của project.");
            }
            if (task == "")
            {
                _request = "Hợp nhất phần đã làm với bản mới của project, giữ ý định của cả hai phía. Yêu cầu ban đầu:\n" + ws.Request;
                plan = new(Level.Medium, "", [], [], null);
            }
            else
            {
                board.Skip(Gates);
                WorkPlan? small = null;
                Proposal? proposal = null;
                for (string? feedback = null; ;)
                {
                    var note = await ReceiveAsync(feedback);
                    _intake = await IntakeAsync(_intake, feedback, note);
                    if (_intake.Answer != null)
                    {
                        team.Say("Phòng Phân tích trả lời", _intake.Answer);
                        return new(Outcome.Answered, "Phòng Phân tích đã trả lời.");
                    }
                    small = _intake.Small is { } one && _catalog.Find(one.Staff) is { CanWrite: true }
                        ? new(Level.Easy, "Việc nhỏ, một người làm trọn nên không cần chia cho nhiều phòng.", [one], [], null) : null;
                    if (small != null) ShowPlan(small);
                    else
                    {
                        proposal = await ProposeAsync(_intake, proposal, feedback);
                        if (proposal == null) return new(Outcome.Failed, "Không ai nhận vai giám đốc được." + Away());
                        if (proposal.Answer != null)
                        {
                            team.Say("Giám đốc trả lời", proposal.Answer);
                            return new(Outcome.Answered, "Giám đốc đã trả lời.");
                        }
                    }
                    if (team.Approval is not { } ask) break;
                    board.Stage(CompanyStage.Approval);
                    team.Say("Trình khách hàng duyệt", "Hồ sơ yêu cầu và bản thiết kế dự án đã sẵn sàng. Công ty chờ bạn duyệt hoặc góp ý.");
                    feedback = await ask(board.Current!, ct);
                    if (string.IsNullOrWhiteSpace(feedback)) { team.Say("Khách hàng đã duyệt", "Công ty chuyển hồ sơ xuống các phòng ban."); break; }
                    team.Say("Khách hàng góp ý hồ sơ", feedback);
                    Remember("KHI DUYỆT HỒ SƠ", feedback);
                }
                if (small != null) plan = small;
                else
                {
                    _design = proposal!.Summary + "\n\n" + proposal.Design;
                    if (proposal.Level != Level.Easy) await BriefAsync(proposal);
                    if (await PlanAsync(_intake, proposal) is not { } made) return new(Outcome.Failed, "Không ai nhận vai giám đốc được." + Away());
                    plan = made;
                    ShowPlan(plan);
                }
                if (plan.Design != "") _design = _design == "" ? plan.Design : _design + "\n\nGIAO ƯỚC GIỮA CÁC PHẦN:\n" + plan.Design;

                List<WorkItem> Of(Phase p) => plan.Tasks.Where(t => t.Phase == p).ToList();
                var undone = new List<WorkItem>();
                _slicing = Of(Phase.Slice).Count > 0;
                if (Of(Phase.Design) is { Count: > 0 } design)
                {
                    await DesignAsync(design);
                    undone.AddRange(_unfinished);
                    if (_replan && proposal != null && await PlanAsync(_intake!, proposal, true) is { } next)
                    {
                        // Mã việc mới nối tiếp mã cũ để không lẫn với việc đã xong.
                        var ids = next.Tasks.Select((t, i) => (t.Id, New: $"T{plan.Tasks.Count + i + 1}")).ToDictionary(x => x.Id, x => x.New);
                        plan = next with
                        {
                            Tasks = [.. design, .. next.Tasks.Select(t => t with { Id = ids[t.Id], After = [.. t.After.Select(a => ids[a])], Phase = t.Phase == Phase.Design ? Phase.Build : t.Phase })]
                        };
                        if (plan.Design != "") _design += "\n\nGIAO ƯỚC SAU KHI KHÁCH DUYỆT GIAO DIỆN (thay phần cũ nếu khác):\n" + plan.Design;
                        _slicing = Of(Phase.Slice).Count > 0;
                        ShowPlan(plan);
                    }
                }
                foreach (var (phase, stage) in new[] { (Phase.Slice, CompanyStage.Slicing), (Phase.Build, CompanyStage.Production) })
                    if (Of(phase) is { Count: > 0 } items)
                    {
                        board.Stage(stage);
                        await ProduceAsync(items);
                        undone.AddRange(_unfinished);
                    }
                _unfinished.Clear();
                _unfinished.AddRange(undone.Distinct());
                if (_writers.Count == 0)
                    return _unfinished.Count > 0 ? new(Outcome.Failed, $"Không ai làm được việc \"{_unfinished[0].Title}\"." + Away())
                        : new(Outcome.Answered, "Đã xong phần nghiên cứu, không có việc sửa file.");
            }
            _level = plan.Level;
            return await AcceptAsync(plan);
        }

        /// <summary>Dọn bàn làm việc. Bị dừng giữa chừng thì gom phần đang làm dở nào ghép được.</summary>
        public async Task CloseAsync()
        {
            try
            {
                if (!ct.IsCancellationRequested) return;
                var lost = 0;
                foreach (var d in _desks.Values.Distinct().Where(d => d is { Writes: true, Joined: false } && d.Space != ws))
                    try { if ((await ws.JoinAsync(d.Space)).Count > 0) lost++; }
                    catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { lost++; }
                if (lost > 0) team.Say("Lưu ý", $"{lost} phần đang làm dở không ghép được vào bản chung nên đã bỏ.");
            }
            finally { if (_open.Count > 0) await ws.CloseDesksAsync(_open); }
        }

        // ---- Tiếp nhận và lập kế hoạch ----

        Staff Fallback => _catalog.Find("dev") is { CanWrite: true } dev ? dev : _catalog.Staff.Skip(1).First(s => s.CanWrite);

        /// <summary>Những bước cần khách, bỏ qua khi khách không yêu cầu trình duyệt.</summary>
        CompanyStage[] Gates => team.Approval == null ? [CompanyStage.Approval, CompanyStage.DesignApproval, CompanyStage.ClientReview] : [];

        void Remember(string when, string feedback)
        {
            _request += $"\n\nGÓP Ý CỦA CHỦ ĐẦU TƯ {when} (ưu tiên hơn ý cũ):\n{feedback}";
            _feedback.Add($"{when}: {feedback}");
        }

        /// <summary>Giám đốc nhận yêu cầu hoặc góp ý của khách và dặn phòng phân tích. Không có lời dặn thì phòng phân tích vẫn làm được.</summary>
        async Task<string> ReceiveAsync(string? feedback)
        {
            board.Stage(CompanyStage.Reception);
            var id = NextId("P");
            board.Add(NewJob(id, feedback == null ? "Tiếp nhận yêu cầu của khách" : "Tiếp nhận góp ý của khách", Boss));
            var prompt = (feedback == null ? "Khách hàng vừa gửi yêu cầu dưới đây" : "Khách hàng vừa góp ý cho hồ sơ và bản thiết kế dự án đã trình") +
                ". Với tư cách Giám đốc kỹ thuật, hãy tiếp nhận rồi giao cho phòng phân tích. Đây chỉ là bước tiếp nhận: đừng đọc cả project, đừng thiết kế, không sửa file.\n" +
                "- note: 2-5 ý ngắn dặn phòng phân tích: khách thật sự cần gì, chỗ nào phải làm rõ, " + (feedback == null ? "rủi ro cần để ý.\n" : "phần nào của hồ sơ và thiết kế phải bổ sung.\n") +
                "- reply: 1-2 câu lời thường báo cho khách là công ty đã hiểu thế nào và bước tiếp theo là gì.\n\n" +
                (feedback == null ? $"YÊU CẦU:\n{_request}" : $"GÓP Ý:\n{feedback}\n\nYÊU CẦU ĐẾN LÚC NÀY:\n{_request}") +
                "\n\nTrả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" + """{"note":"","reply":""}""";
            if (await AssignAsync(id, Chain(Boss), prompt, ws, Access.ReadOnly, Led(prompt)) is not { } x) return "";
            Lead(x.Staff, x.Answer, x.Person);
            if (FindJson(x.Answer.Result.Text) is not { } j) return "";
            var (note, reply) = (Text(j, "note"), Text(j, "reply"));
            if (reply != "") team.Say("Giám đốc tiếp nhận", reply);
            board.Update(id, k => k with { Report = $"{reply}\n\n**Dặn phòng Phân tích**\n{note}".Trim() });
            return note;
        }

        /// <summary>Phiên làm việc đang mở của giám đốc, để họ khỏi đọc lại từ đầu.</summary>
        Resume? Led(string prompt) => _led.GetValueOrDefault(Boss.Id) is not { Result.SessionId: not null } last ? null
            : new Resume(new() { Space = ws, Staff = Boss, Person = "", Last = last }, prompt);

        async Task<Intake> IntakeAsync(Intake? old, string? feedback, string note = "")
        {
            board.Stage(CompanyStage.Intake);
            var analyst = _catalog.Find("analyst") ?? Boss;
            var before = await ws.DiffAsync();
            var id = NextId("P");
            board.Add(NewJob(id, feedback == null ? "Tiếp nhận và phân tích yêu cầu" : "Phân tích lại theo góp ý của khách", analyst));
            var format = "Trả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" +
                """{"name":"tên dự án","description":"","goals":["mục tiêu"],"requirements":[{"id":"R1","title":"","accept":""}],"assumptions":[""],"notes":"","level":"easy|medium|hard","small":{"staff":"id","title":"","brief":""},"changes":[],"answer":""}""";
            if (note != "") note = $"GIÁM ĐỐC DẶN:\n{note}\n\n";
            var resume = feedback == null || _analystAnswer?.Answer.Result.SessionId == null ? null
                : new Resume(new() { Space = ws, Staff = _analystAnswer.Value.Staff, Person = _analystAnswer.Value.Person, Last = _analystAnswer.Value.Answer },
                    $"Khách hàng đã xem hồ sơ và bản thiết kế, và góp ý:\n{feedback}\n\n{note}Phân tích lại: sửa mọi chỗ trong hồ sơ mà góp ý này ảnh hưởng, giữ nguyên phần khách không nhắc tới. " +
                    $"Trả lại toàn bộ hồ sơ sau khi sửa; changes liệt kê ngắn từng điểm đã bổ sung hoặc sửa, để khách thấy góp ý đã vào hồ sơ. {format}");
            var a = await AssignAsync(id, Chain(analyst),
                "Bạn là Chuyên viên phân tích yêu cầu của một công ty phần mềm. Chủ đầu tư vừa gửi yêu cầu dưới đây và có thể không rành kỹ thuật. " +
                "Đọc project trong thư mục hiện tại vừa đủ để hiểu hiện trạng, rồi lập hồ sơ dự án. Bạn không sửa file.\n\n" +
                "- description: 2-5 câu bằng lời thường: dự án là gì, dành cho ai, lần này làm gì.\n" +
                "- requirements: tách yêu cầu thành từng mục kiểm chứng được, accept là tiêu chí nghiệm thu. Không thêm tính năng khách không cần.\n" +
                "- assumptions: chỗ nào khách chưa nói rõ thì chọn cách hợp lý nhất và ghi lại. Không hỏi lại.\n" +
                "- notes: cho giám đốc kỹ thuật, để họ khỏi đọc lại từ đầu: file và phần liên quan, lệnh build và test, rủi ro.\n" +
                $"- {LevelGuide}\n" +
                "- small: chỉ điền khi level là easy và một người làm trọn được. Chọn người rẻ nhất làm tốt; brief đủ để họ làm ngay.\n" +
                "- Nếu đây chỉ là câu hỏi, không cần sửa file, thì để requirements rỗng và trả lời đầy đủ trong answer.\n\n" +
                $"NHÂN SỰ:\n{Roster(o)}\n" + (string.IsNullOrWhiteSpace(o.Dossier) ? "" : $"HỒ SƠ DỰ ÁN LẦN TRƯỚC (cập nhật nếu cần):\n{o.Dossier}\n\n") +
                (old == null || feedback == null ? "" : $"HỒ SƠ ĐÃ TRÌNH, CẦN SỬA THEO GÓP Ý:\n{old.Brief.ToText()}\n\n") +
                (feedback == null ? "" : "changes: liệt kê ngắn từng điểm đã bổ sung hoặc sửa so với hồ sơ đã trình.\n\n") +
                $"{note}YÊU CẦU CỦA CHỦ ĐẦU TƯ:\n{_request}\n\n{format}",
                ws, Access.ReadOnly, resume);
            _analystAnswer = a ?? _analystAnswer;
            await team.WarnIfChanged(ws, before);
            var intake = (a == null ? null : ParseIntake(a.Value.Answer.Result.Text))
                ?? (old == null ? null : old with { Small = null, Changes = "" }) ?? new(new(Path.GetFileName(ws.ProjectDir), task, [], [], []), Level.Medium, "", null, null);
            if (intake.Answer != null) { board.Update(id, j => j with { Report = intake.Answer }); return intake; }
            board.SetBrief(intake.Brief);
            board.Update(id, j => j with { Report = intake.Brief.ToText() });
            board.Write("Hồ sơ yêu cầu", analyst.Title, $"# {intake.Brief.Name}\n{intake.Brief.ToText()}", intake.Changes);
            team.Say((feedback == null ? "Hồ sơ dự án: " : "Hồ sơ dự án đã sửa: ") + intake.Brief.Name, (intake.Changes == "" ? "" : $"**Đã bổ sung**\n{intake.Changes}\n\n") + intake.Brief.ToText());
            return intake;
        }

        const string PlanFormat = """{"level":"easy|medium|hard","summary":"giải pháp, 1-3 câu, lời thường cho khách","design":"bản thiết kế dự án, markdown ngắn","tasks":[{"id":"T1","phase":"design|slice|build","staff":"id","title":"tên việc ngắn","brief":"hướng dẫn","after":[],"covers":["R1"],"readOnly":false}],"reviewers":["id"],"answer":""}""";

        /// <summary>Giám đốc thiết kế dự án để trình khách. Chưa chia việc, vì khách còn có thể đổi ý.</summary>
        async Task<Proposal?> ProposeAsync(Intake intake, Proposal? old, string? feedback)
        {
            board.Stage(CompanyStage.Planning);
            var id = NextId("P");
            board.Add(NewJob(id, feedback == null ? "Thiết kế dự án" : "Bổ sung thiết kế dự án theo góp ý", Boss));
            var prompt = "Bạn là Giám đốc kỹ thuật của một công ty phần mềm. Phòng phân tích đã lập hồ sơ yêu cầu. " +
                "Xem thêm project trong thư mục hiện tại khi cần, rồi thiết kế dự án để trình chủ đầu tư duyệt. Bạn không sửa file, và chưa chia việc ở bước này.\n\n" +
                "- summary: giải pháp, 1-3 câu lời thường cho khách.\n" +
                "- design: bản thiết kế dự án, markdown ngắn, khách không rành kỹ thuật vẫn hiểu: các màn hình hoặc phần chính và nội dung từng phần, cách người dùng đi qua chúng, " +
                "công nghệ và lý do chọn, những gì không làm lần này, rủi ro.\n" +
                "- interface: true nếu phải làm mới hoặc thay đổi giao diện.\n" +
                (feedback == null ? "" : "- changes: liệt kê ngắn từng điểm đã bổ sung hoặc sửa so với bản đã trình.\n") +
                $"- {LevelGuide}\n- Nếu đây chỉ là câu hỏi, không cần sửa file, thì để design rỗng và trả lời đầy đủ trong answer.\n\n" +
                $"YÊU CẦU CỦA CHỦ ĐẦU TƯ:\n{_request}\n\nHỒ SƠ CỦA PHÒNG PHÂN TÍCH:\n{intake.Brief.ToText()}\n\nGHI CHÚ KỸ THUẬT:\n{intake.Notes}\n\n" +
                (feedback == null || old == null ? "" : $"KHÁCH GÓP Ý:\n{feedback}\n\nTHIẾT KẾ ĐÃ TRÌNH, CẦN BỔ SUNG THEO GÓP Ý:\n{old.Summary}\n{old.Design}\n\n") +
                "Trả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" +
                """{"level":"easy|medium|hard","summary":"","design":"","interface":true,"changes":[],"answer":""}""";
            var before = await ws.DiffAsync();
            if (await AssignAsync(id, Chain(Boss), prompt, ws, Access.ReadOnly, Led(prompt)) is not { } x) return null;
            await team.WarnIfChanged(ws, before);
            Lead(x.Staff, x.Answer, x.Person);
            var p = ParseProposal(x.Answer.Result.Text) ?? new(intake.Level, "", x.Answer.Result.Text, true, "", null);
            if (p.Answer != null) return p;
            var text = (p.Summary + "\n\n" + p.Design).Trim();
            board.SetPlan(text);
            board.Write("Thiết kế dự án", Boss.Title, text, p.Changes);
            board.Update(id, j => j with { Report = text });
            team.Say(feedback == null ? "Bản thiết kế dự án" : "Bản thiết kế dự án đã bổ sung", (p.Changes == "" ? "" : $"**Đã bổ sung**\n{p.Changes}\n\n") + text);
            return p;
        }

        /// <summary>Khách đã duyệt: từng phòng chuyên môn phân tích sâu phần của mình cùng lúc, viết tài liệu cho người làm.</summary>
        async Task BriefAsync(Proposal proposal)
        {
            board.Stage(CompanyStage.Briefing);
            var facts = $"\n\nYÊU CẦU CỦA CHỦ ĐẦU TƯ:\n{_request}\n\nHỒ SƠ YÊU CẦU ĐÃ DUYỆT:\n{_intake!.Brief.ToText()}\n\nTHIẾT KẾ DỰ ÁN ĐÃ DUYỆT:\n{_design}\n\nGHI CHÚ KỸ THUẬT:\n{_intake.Notes}\n\n" +
                $"Viết tài liệu bằng markdown trong tin nhắn cuối, tối đa khoảng 700 từ, chỉ ghi điều người làm cần. Không sửa file. {Vi}";
            async Task<string> One(string staff, string title, string ask)
            {
                if (_catalog.Find(staff) is not { } s) return "";
                var id = $"C{board.Current!.Jobs.Count(j => j.Id[0] == 'C') + 1}";
                board.Add(NewJob(id, title, s));
                if (await AssignAsync(id, Chain(s), $"Bạn là {s.Title} trong một công ty phần mềm. Khách hàng đã duyệt hồ sơ dự án; trước khi chia việc, phòng của bạn phân tích phần chuyên môn. {ask}{facts}", ws, Access.ReadOnly) is not { } x) return "";
                var text = x.Answer.Result.Text.Trim();
                board.Write(title, x.Staff.Title, text);
                team.Say($"{x.Person} ({x.Staff.Title}): {title}", text);
                return Cut(text, MaxReportChars);
            }
            var before = await ws.DiffAsync();
            var ui = proposal.Interface ? One("designer", "Phân tích giao diện",
                "Viết: danh sách màn hình và mục đích; bố cục từng màn hình trên máy tính và điện thoại; phong cách, bảng màu (mã màu), phông và cỡ chữ; các trạng thái (rỗng, đang tải, lỗi, thành công); ảnh và icon cần có.") : Task.FromResult("");
            var tech = One("senior_dev", "Thiết kế kỹ thuật",
                "Đọc project trong thư mục hiện tại nếu đã có code. Viết: cấu trúc file; các module và nhiệm vụ; dữ liệu và luồng dữ liệu; giao ước giữa các phần (tên file, hàm, id, class); lệnh build và test; rủi ro kỹ thuật và cách tránh.");
            var test = One("tester", "Kế hoạch kiểm thử",
                "Với từng yêu cầu, viết các ca kiểm thử gồm trường hợp thường, nhập sai và biên, ghi rõ cách thử và kết quả mong đợi.");
            (_uiPaper, _techPaper, _testPaper) = (await ui, await tech, await test);
            await team.WarnIfChanged(ws, before);
        }

        async Task<WorkPlan?> PlanAsync(Intake intake, Proposal proposal, bool drawn = false)
        {
            board.Stage(CompanyStage.Briefing);
            var id = NextId("P");
            board.Add(NewJob(id, drawn ? "Chia lại việc theo giao diện đã duyệt" : "Chia việc cho các phòng", Boss));
            var rules =
                "NGUYÊN TẮC:\n" +
                "- design: chốt giao ước giữa các phần để cả đội làm theo (cấu trúc file, tên hàm, kiểu dữ liệu, id, class), nhất là chỗ tài liệu của các phòng chưa khớp nhau. " +
                "Mọi nhân viên đều được đọc bản này, bản thiết kế dự án và tài liệu của phòng liên quan, nên brief không cần chép lại.\n" +
                "- Dự án có màn hình mới hoặc làm lại giao diện thì đi đủ ba bước như công ty phần mềm: design, slice, build. Chỉ chỉnh vài chỗ trên giao diện có sẵn thì bỏ slice; không đụng giao diện thì bỏ cả design.\n" +
                "- phase design (designer): bàn giao ảnh thiết kế hoàn chỉnh của từng màn hình, thiet-ke/<màn hình>.png kèm ghi chú thiet-ke/<màn hình>.md, như file Photoshop. Chưa viết code. " +
                "Có từ hai màn hình trở lên thì một việc làm màn hình chính và phong cách chung trước, rồi mỗi màn hình còn lại một người, after việc đó. Cần từ bốn ảnh trở lên thì chia cho hai ba họa sĩ vẽ song song, brief của mỗi người ghi cùng một mô tả phong cách để ảnh đồng bộ. Bạn duyệt xong mới sang bước sau.\n" +
                "- phase slice (cutter): cắt bản thiết kế đã duyệt thành asset và dựng mockup tĩnh ngay trong file của sản phẩm. Một việc làm phần dùng chung (biến màu, chữ, thành phần, icon), " +
                "rồi mỗi màn hình một người, after việc đó. brief ghi rõ file mockup, thư mục asset, id và class theo giao ước.\n" +
                "- phase build: lập trình, tài liệu và những việc còn lại. Kỹ sư dùng lại nguyên mockup và asset, chỉ nối dữ liệu và xử lý. Mỗi module hoặc tính năng một người. Project có test thì người viết code viết luôn test cho phần của mình.\n" +
                "- Nhiều người làm cùng lúc. Chia thành các phần nhỏ, độc lập, để những việc không có after chạy song song. " +
                $"Một chức vụ nhận được nhiều việc cùng lúc (mỗi việc một người). Tối đa {MaxTasks} việc.\n" +
                "- Mỗi người làm trên bản sao riêng rồi được ghép lại, nên hai việc song song không được sửa cùng một file. " +
                "Khi các phần phải khớp nhau, ghi giao ước trong design.\n" +
                "- after chỉ ghi những việc thật sự phải xong trước, ví dụ khung chung hoặc bản thiết kế. Việc nối các phần lại để sau cùng.\n" +
                "- Phần quá nhỏ (vài chục dòng) thì gộp với phần gần nó, vì mỗi việc tốn thêm một lần đọc project. Tester và người review do công ty tự gọi, đừng tạo việc cho họ.\n" +
                "- Chọn người rẻ nhất mà vẫn làm tốt. Tính cả chi phí làm lại nếu họ làm hỏng. Dùng đúng phòng: giao diện cho thiết kế, ảnh cho họa sĩ, tài liệu cho biên tập.\n" +
                "- brief phải đủ để người nhận làm ngay: file nào, làm gì, tiêu chí đạt, cách kiểm tra. Họ không thấy những gì bạn vừa đọc.\n" +
                "- covers là mã các yêu cầu mà việc này đáp ứng. Mọi yêu cầu đều phải có việc đáp ứng.\n" +
                "- Người review phải khác hãng với người viết. easy và medium: một người. hard: tối đa hai người.\n" +
                $"- {LevelGuide}\n" +
                "- Nếu đây chỉ là câu hỏi, không cần sửa file, thì để tasks rỗng và trả lời đầy đủ trong answer.\n\n";
            var format = "Trả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" + PlanFormat;
            var full = "Bạn là Giám đốc kỹ thuật của một công ty phần mềm. Nhân viên là các model AI khác nhau. " +
                "Khách hàng đã duyệt hồ sơ và bản thiết kế dự án, các phòng chuyên môn đã phân tích phần của mình. Hãy chia việc cho các phòng. Bạn không tự sửa file.\n\n" +
                (drawn ? "LƯU Ý: giao diện đã thiết kế xong trong thư mục hiện tại và khách đã duyệt, kèm thay đổi yêu cầu. Chỉ chia các việc phase slice và build còn lại cho đủ mọi màn hình đã duyệt, đừng tạo việc design.\n\n" : "") +
                $"NHÂN SỰ (giá là USD cho 1 triệu token vào/ra):\n{Roster(o)}\n{rules}" +
                $"YÊU CẦU CỦA CHỦ ĐẦU TƯ:\n{_request}\n\nHỒ SƠ CỦA PHÒNG PHÂN TÍCH:\n{intake.Brief.ToText()}\n\nGHI CHÚ KỸ THUẬT:\n{intake.Notes}\n\n" +
                $"THIẾT KẾ DỰ ÁN ĐÃ DUYỆT:\n{_design}\n\n{Papers(true, true, true)}" + format;

            var before = await ws.DiffAsync();
            var led = await AssignAsync(id, Chain(Boss), full, ws, Access.ReadOnly, Led(full));
            if (led is not { } x) return null;
            await team.WarnIfChanged(ws, before);
            Lead(x.Staff, x.Answer, x.Person);
            var plan = ParsePlan(x.Answer.Result.Text) ?? new(proposal.Level, "Không đọc được bản phân công nên giao trọn cho một kỹ sư.",
                [new("T1", Fallback.Id, "Thực hiện yêu cầu", _request, false, [], [])], ["qa"], null);
            // Việc của phòng thiết kế mà không phải chờ code cũng thuộc giai đoạn thiết kế.
            var phases = new Dictionary<string, Phase>();
            return plan with
            {
                Tasks = plan.Tasks.Select(t =>
                {
                    var want = t.Phase == Phase.Slice || StaffOf(t).Id == "cutter" ? Phase.Slice
                        : t.Phase == Phase.Design || StaffOf(t).Dept == "Phòng Thiết kế" ? Phase.Design : Phase.Build;
                    // Không việc nào được chạy trước giai đoạn của việc nó cần.
                    foreach (var a in t.After) if (phases[a] > want) want = Phase.Build;
                    if (want == Phase.Design && t.After.Any(a => phases[a] != Phase.Design)) want = Phase.Build;
                    phases[t.Id] = want;
                    return t with { Phase = want };
                }).ToList()
            };
        }

        string Papers(bool ui, bool tech, bool test) =>
            (ui && _uiPaper != "" ? $"PHÂN TÍCH GIAO DIỆN CỦA PHÒNG THIẾT KẾ:\n{_uiPaper}\n\n" : "") + (tech && _techPaper != "" ? $"THIẾT KẾ KỸ THUẬT CỦA PHÒNG KỸ THUẬT:\n{_techPaper}\n\n" : "") +
            (test && _testPaper != "" ? $"KẾ HOẠCH KIỂM THỬ CỦA PHÒNG KIỂM ĐỊNH:\n{_testPaper}\n\n" : "");

        /// <summary>Tên lạ, hoặc giao cho giám đốc, thì chuyển về kỹ sư phần mềm.</summary>
        Staff StaffOf(WorkItem t) => _catalog.Find(t.Staff) is { } s && s != _catalog.Staff[0] ? s : Fallback;

        void ShowPlan(WorkPlan plan)
        {
            if (board.Current!.Plan == "" || _design == "") board.SetPlan(plan.Summary);
            board.Skip([
                .. Gates,
                .. plan.Tasks.Any(t => t.Phase == Phase.Design) ? [] : new[] { CompanyStage.Design, CompanyStage.DesignReview, CompanyStage.DesignApproval },
                .. plan.Tasks.Any(t => t.Phase == Phase.Slice) ? [] : new[] { CompanyStage.Slicing },
                .. _design == "" ? new[] { CompanyStage.Planning, CompanyStage.Briefing } : [],
                .. plan.Level == Level.Easy ? new[] { CompanyStage.Acceptance } : []]);
            board.ReplacePlanned(plan.Tasks.Where(t => board.Current!.Jobs.All(j => j.Id != t.Id || j.State == JobState.Waiting)).Select(t => NewJob(t.Id, t.Title, StaffOf(t), t, true)));
            var parts = string.Join("\n", plan.Tasks.Select(t =>
                $"- {t.Id}. {t.Phase switch { Phase.Design => "[Thiết kế] ", Phase.Slice => "[Cắt giao diện] ", _ => "" }}{t.Title}: {StaffOf(t).Title} ({PickFor(StaffOf(t), o)})" + (t.After.Length > 0 ? $", sau {string.Join(", ", t.After)}" : "")));
            var text = plan.Summary + (plan.Design == "" ? "" : "\n\n" + plan.Design) + "\n\n**Phân công**\n" + parts;
            board.Write("Kế hoạch công việc", Boss.Title, text);
            team.Say($"Kế hoạch công việc, mức {LevelName(plan.Level)}", text);
        }

        Job NewJob(string id, string title, Staff s, WorkItem? t = null, bool planned = false) => new(id, title, t?.Brief ?? "", s.Dept, s.Title, "", null, "",
            JobState.Waiting, t?.After ?? [], t?.Covers ?? [], "", null, TimeSpan.Zero, null, "", planned, s.Id);

        // ---- Giao một việc cho một người ----

        /// <summary>Người được giao, rồi tới những người làm thay, bỏ ai không có mặt.</summary>
        List<Staff> Chain(Staff first) =>
            new[] { first }.Concat(first.Backup.Select(_catalog.Find).OfType<Staff>()).Where(s => o.Available.Contains(s.Agent)).ToList();

        Leave? Off(Staff s) => _leaves.Of(s.Agent, PickFor(s, o).Model);

        /// <summary>Câu báo ai đang nghỉ, để khách hiểu vì sao việc không xong.</summary>
        string Away()
        {
            var off = _leaves.Current.Where(l => o.Available.Contains(l.Agent)).Select(l => $"{LeaveBook.Who(l)} ({LeaveBook.Why(l.Reason)}, {_leaves.When(l)})").ToList();
            return off.Count == 0 ? "" : " Đang nghỉ: " + string.Join("; ", off) + ".";
        }

        /// <summary>Mọi người làm được việc này đều nghỉ: chờ người về sớm nhất nếu đáng chờ. Trả về false nếu không chờ.</summary>
        async Task<bool> WaitAsync(string job, List<Staff> people, bool patient, DateTimeOffset since)
        {
            bool Closed() => o.Available.All(a => _leaves.Out(a) != null);
            if (people.Count == 0) return false;
            // Vừa có người về thì khỏi chờ.
            if (people.Any(s => Off(s) == null)) return true;
            var closed = Closed();
            var limit = since + (closed ? ClosedWait : patient ? ShortWait : TimeSpan.Zero);
            if (people.Min(s => Off(s)?.Until) is not { } back || back > limit) return false;
            var clock = _leaves.Clock(back);
            board.Update(job, j => j with { State = JobState.Waiting, Activity = $"Chờ {string.Join(" hoặc ", people.Select(s => s.Title).Distinct())} đi làm lại, khoảng {clock}" });
            if (closed && board.Pause(back))
                team.Say("Công ty tạm đóng cửa", $"Tất cả AI đều đang nghỉ.{Away()} Công ty tự mở cửa làm tiếp lúc {clock}, bạn cứ để app chạy. Phần đã làm được giữ nguyên.");
            try
            {
                while (people.All(s => Off(s) != null))
                {
                    var left = (people.Min(s => Off(s)?.Until) ?? limit) - _leaves.Now();
                    if (_leaves.Now() > limit) return false;
                    await _leaves.Sleep(TimeSpan.FromSeconds(Math.Clamp(left.TotalSeconds, 0.2, 10)), ct);
                }
            }
            finally { if (!Closed()) board.Pause(null); }
            return true;
        }

        /// <summary>Patient: người duy nhất làm được việc này đang nghỉ thì chờ họ một lát.</summary>
        async Task<(Staff Staff, Answer Answer, string Person)?> AssignAsync(string job, IEnumerable<Staff> chain, string prompt, Workspace at,
            Access access, Resume? resume = null, bool patient = true, bool wait = true)
        {
            var people = chain.ToList();
            var owner = people.FirstOrDefault() ?? resume?.Desk.Staff;
            var handover = "";
            var title = board.Current!.Jobs.First(j => j.Id == job).Title;
            async Task<(Staff, Answer, string)?> Try(Staff s, Pick pick, string text, string? session, string? prefer)
            {
                var person = board.Hire(s.Id, _catalog.Staff.IndexOf(s), _catalog.Staff.Count, prefer);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                board.Update(job, j => j with
                {
                    Staff = s.Id, Dept = s.Dept, Role = s.Title, Person = person, Agent = s.Agent, Model = pick.ToString(), State = JobState.Working,
                    Started = DateTimeOffset.Now, Activity = handover == "" ? "Đang đọc việc được giao" : "Đang nhận bàn giao",
                    CoverFor = s == owner ? "" : owner?.Title ?? ""
                });
                Answer a;
                try { a = await team.Call($"{title} ({person}, {s.Title})", s.Agent, pick, text + Experience(job, s, pick, owner), at, access, o, ct, session, Watch(job, at)); }
                finally
                {
                    board.Release(person);
                    board.Update(job, j => j with { Worked = j.Worked + watch.Elapsed, Activity = "" });
                }
                var usd = a.Result.Usage == Usage.Zero ? null : _catalog.Cost(s.Agent, pick, a.Result.Usage);
                board.Update(job, j => j with
                {
                    Usd = usd == null ? j.Usd : (j.Usd ?? 0) + usd, State = a.Result.Ok ? JobState.Done : JobState.Failed,
                    Report = a.Result.Ok ? a.Result.Text : a.Result.Error ?? ""
                });
                if (a.Result.Ok) return (s, a, person);
                var left = _leaves.Of(s.Agent, pick.Model);
                team.Say(left == null ? $"{person} ({s.Title}) không làm được, tìm người thay" : $"{person} ({s.Title}) phải nghỉ, bàn giao: {title}",
                    left == null ? a.Result.Error ?? "" : $"{LeaveBook.Why(left.Reason)}, {_leaves.When(left)}.");
                if (access == Access.Write)
                    handover = $"\n\nBÀN GIAO: {person} ({s.Title}) đã làm phần này rồi phải dừng giữa chừng. Thư mục hiện tại còn nguyên phần dở. " +
                        "Xem nó trước (git status, git diff nếu có Git), giữ những gì dùng được rồi làm tiếp, đừng làm lại từ đầu." +
                        (a.Result.Text == "" ? "" : $"\nGhi chú cuối của họ:\n{Cut(a.Result.Text, 1500)}");
                return null;
            }

            var failed = new HashSet<Staff>();
            if (resume is { Desk: { Last: { } last } old } && _leaves.Of(old.Staff.Agent, last.Pick.Model) == null)
            {
                if (await Try(old.Staff, last.Pick, resume.Prompt, last.Result.SessionId, old.Person) is { } same) return same;
                if (Off(old.Staff) == null) failed.Add(old.Staff);
            }
            var since = _leaves.Now();
            do
            {
                foreach (var s in people.Where(s => !failed.Contains(s) && Off(s) == null))
                {
                    if (await Try(s, PickFor(s, o), prompt + handover, null, null) is { } done) return done;
                    if (Off(s) == null) failed.Add(s);
                }
            } while (wait && await WaitAsync(job, people.Where(s => !failed.Contains(s)).ToList(), patient, since));
            if (people.Any(s => Off(s) != null))
                board.Update(job, j => j with { State = JobState.Failed, Activity = "", Report = "Không có ai làm được việc này lúc này." + Away() });
            return null;
        }

        Action<AgentEvent> Watch(string job, Workspace at)
        {
            var text = "";
            // Người xem chỉ cần tên file, không cần đường dẫn tới bản sao.
            string[] roots = [at.WorkDir + "\\", at.WorkDir.Replace('\\', '/') + "/", at.WorkDir.Replace("\\", "\\\\") + "\\\\"];
            return e =>
            {
                foreach (var root in roots) e = e with { Text = e.Text.Replace(root, "", StringComparison.OrdinalIgnoreCase) };
                team.Work(job, e);
                string now;
                if (e.Kind == EventKind.Text)
                {
                    text += e.Text;
                    if (text.Length > 4000) text = text[^2000..];
                    now = text.Contains('{') && text.Contains('"') && Structured(job) ? "Đang viết kết quả" : LastLine(text);
                }
                else (text, now) = ("", e.Kind == EventKind.Tool ? LiveText.Tool(e.Text) : e.Text);
                now = now.ReplaceLineEndings(" ").Trim();
                if (now.Length > 160) now = now[..160] + "…";
                if (now != "") board.Update(job, j => j.Active ? j with { Activity = now } : j);
            };
            // Phân tích, kế hoạch và nghiệm thu trả lời bằng JSON, đọc dở dang thì khó hiểu.
            static bool Structured(string id) => id[0] is 'P' or 'N' or 'D' or 'V' or 'H';
        }

        static string LastLine(string t) => t.Split('\n').Select(l => l.Trim(' ', '#', '*', '\r')).LastOrDefault(l => l != "") ?? "";

        // ---- Sản xuất song song ----

        async Task ProduceAsync(IReadOnlyList<WorkItem> items)
        {
            _unfinished.Clear();
            items = items.Select(t => t with { ReadOnly = t.ReadOnly || !StaffOf(t).CanWrite }).ToList();
            foreach (var d in _desks.Values) d.Taken = false;
            foreach (var t in items.Where(t => board.Current!.Jobs.All(j => j.Id != t.Id))) board.Add(NewJob(t.Id, t.Title, StaffOf(t), t, true));
            // Một việc duy nhất, hoặc project không có Git, thì làm thẳng trên bản chung.
            var shared = !ws.Isolated || items.Count == 1;
            using var slots = new SemaphoreSlim(ws.Isolated ? Math.Clamp(o.MaxParallel, 1, 12) : 1);
            var running = new Dictionary<string, Task<bool>>();
            foreach (var t in items)
                running[t.Id] = OneAsync(t, items, ws.Isolated ? [.. t.After.Where(running.ContainsKey).Select(a => running[a])] : [.. running.Values],
                    [.. t.After.Where(running.ContainsKey).Select(a => running[a])], slots, shared);
            await Task.WhenAll(running.Values);
        }

        async Task<bool> OneAsync(WorkItem t, IReadOnlyList<WorkItem> all, Task<bool>[] wait, Task<bool>[] need, SemaphoreSlim slots, bool shared)
        {
            await Task.WhenAll(wait);
            if (need.Any(n => !n.Result))
            {
                board.Update(t.Id, j => j with { State = JobState.Blocked, Report = "Việc cần có trước đã không hoàn thành." });
                lock (_unfinished) _unfinished.Add(t);
                return false;
            }
            await slots.WaitAsync(ct);
            try
            {
                var ok = await WorkAsync(t, all, shared);
                if (!ok && !t.ReadOnly) lock (_unfinished) _unfinished.Add(t);
                if (!ok && StaffOf(t).Id == "artist")
                {
                    // Thiếu ảnh thì đồng nghiệp vẫn làm tiếp, chừa đúng chỗ để bổ sung sau.
                    lock (_reports) _reports.Add((t, $"### {t.Id}. {t.Title}\nCHƯA CÓ ẢNH vì họa sĩ không làm được lúc này. Chừa đúng chỗ, tên file và kích thước, dùng nền màu tạm để bổ sung sau."));
                    return true;
                }
                return ok || t.ReadOnly; // nghiên cứu thiếu thì vẫn làm tiếp được
            }
            // Lỗi Git hay đĩa của một người không làm hỏng phần của người khác.
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                board.Update(t.Id, j => j with { State = JobState.Failed, Report = e.Message });
                team.Say($"{t.Id}. {t.Title} gặp lỗi", e.Message);
                lock (_unfinished) _unfinished.Add(t);
                return false;
            }
            finally { slots.Release(); }
        }

        async Task<bool> WorkAsync(WorkItem t, IReadOnlyList<WorkItem> all, bool shared)
        {
            var staff = StaffOf(t);
            var readOnly = t.ReadOnly;
            var old = ReuseDesk(t, staff, shared);
            Workspace at;
            if (old != null)
            {
                at = old.Space;
                if (at != ws) await ws.RefreshDeskAsync(at);
            }
            else if (shared) at = ws;
            else
            {
                board.Update(t.Id, j => j with { Activity = "Đang chuẩn bị bàn làm việc" });
                at = await ws.OpenDeskAsync();
                lock (_open) _open.Add(at);
            }
            var desk = new Desk { Space = at, Staff = staff, Person = old?.Person ?? "", Last = old?.Last, Writes = !readOnly, Taken = true };
            lock (_desks) _desks[t.Id] = desk;
            var before = at == ws && readOnly ? await ws.DiffAsync() : "";
            var resume = old == null ? null : new Resume(old,
                "Phần đã làm chưa đạt. Kiểm tra từng góp ý và sửa những lỗi đúng; góp ý nào sai thì giải thích. Thư mục đã có thêm phần của đồng nghiệp. " +
                $"Chạy lại kiểm tra. Không commit.\n\n{t.Brief}\n\n{Vi}");
            var done = await AssignAsync(t.Id, Chain(staff).Where(s => readOnly || s.CanWrite), StaffPrompt(staff, t, all, readOnly),
                at, readOnly ? Access.ReadOnly : Access.Write, resume);
            if (at == ws && readOnly) await team.WarnIfChanged(ws, before);
            if (done is not { } x) return false;
            (desk.Staff, desk.Last, desk.Person) = (x.Staff, x.Answer, x.Person);

            if (!readOnly && at != ws && !await JoinAsync(t, desk)) return false;
            desk.Joined = true;
            team.Say($"{x.Person} ({x.Staff.Title}) báo cáo: {t.Title}", x.Answer.Result.Text);
            lock (_reports)
            {
                _reports.Add((t, $"### {t.Id}. {t.Title} ({x.Staff.Title})\n{x.Answer.Result.Text}"));
                if (!readOnly) _writers.Add(x.Staff);
            }
            return true;
        }

        Desk? ReuseDesk(WorkItem t, Staff staff, bool shared)
        {
            if (t.Continues == null) return null;
            lock (_desks)
            {
                var d = _desks.GetValueOrDefault(t.Continues);
                if (d is not { Taken: false, Last.Result.SessionId: not null } || d.Staff != staff || d.Last.Pick != PickFor(staff, o) || d.Space == ws && !shared) return null;
                d.Taken = true;
                return d;
            }
        }

        async Task<bool> JoinAsync(WorkItem t, Desk desk)
        {
            board.Update(t.Id, j => j with { State = JobState.Merging, Activity = "Chờ ghép vào bản chung" });
            await _joining.WaitAsync(ct);
            try
            {
                var conflicts = await ws.JoinAsync(desk.Space);
                for (var round = 0; conflicts.Count > 0; round++)
                {
                    if (round == 2)
                    {
                        board.Update(t.Id, j => j with { State = JobState.Failed, Report = "Không ghép được với phần của đồng nghiệp: " + string.Join(", ", conflicts) });
                        team.Say($"Không ghép được: {t.Title}", string.Join("\n", conflicts));
                        return false;
                    }
                    team.Say($"{desk.Person} hợp nhất phần trùng với đồng nghiệp", string.Join("\n", conflicts));
                    var prompt = $"""
                        Phần của bạn đã được trộn với phần đồng nghiệp vừa hoàn thành, nhưng các file sau trùng chỗ:
                        {string.Join('\n', conflicts)}

                        Hợp nhất từng file: giữ ý định của cả hai phía, xoá hết dấu <<<<<<<, =======, >>>>>>>.
                        Phía trên dấu ======= là bản chung có phần của đồng nghiệp, phía dưới là phần của bạn. Sau đó build và chạy test nếu có. Không commit.

                        VIỆC CỦA BẠN: {t.Title}
                        {t.Brief}

                        {Vi}
                        """;
                    var done = await AssignAsync(t.Id, Chain(round == 0 ? desk.Staff : _catalog.Find("senior_dev") ?? Fallback).Where(s => s.CanWrite), prompt, desk.Space, Access.Write,
                        round == 0 && desk.Last?.Result.SessionId != null ? new Resume(desk, prompt) : null);
                    if (done is not { } x) return false;
                    (desk.Staff, desk.Last, desk.Person) = (x.Staff, x.Answer, x.Person);
                    board.Update(t.Id, j => j with { State = JobState.Merging, Activity = "Đang ghép vào bản chung" });
                    conflicts = await ws.JoinAsync(desk.Space);
                }
                board.Update(t.Id, j => j with { State = JobState.Done, Activity = "" });
                return true;
            }
            finally { _joining.Release(); }
        }

        string Reports(IEnumerable<(WorkItem Item, string Text)> list)
        {
            var some = list.ToList();
            var each = Math.Clamp(30000 / Math.Max(1, some.Count), 1500, MaxReportChars);
            return string.Join("\n\n", some.Select(r => Cut(r.Text, each)));
        }

        string StaffPrompt(Staff s, WorkItem t, IReadOnlyList<WorkItem> all, bool readOnly)
        {
            List<(WorkItem Item, string Text)> earlier;
            lock (_reports) earlier = _reports.Where(r => t.After.Contains(r.Item.Id) || !ws.Isolated).ToList();
            var others = all.Where(x => x.Id != t.Id).Select(x => $"- {x.Id}. {x.Title} ({StaffOf(x).Title})").ToList();
            return $"Bạn là {s.Title} trong một công ty phần mềm. Giám đốc kỹ thuật giao cho bạn một phần việc của dự án. Làm trong thư mục hiện tại.\n" +
                (readOnly ? "Chỉ đọc, không sửa file.\n"
                    : "Chỉ làm phần được giao và chỉ sửa những file phần đó cần. Đồng nghiệp đang làm các phần khác cùng lúc trên bản sao của họ, công ty sẽ ghép lại sau; " +
                      "phần của họ chưa có ở đây thì làm theo giao ước trong hướng dẫn, đừng làm thay. Chạy build/test phù hợp nếu có. Không commit, không push.\n") +
                (s.Id == "artist" ? "Tạo ảnh bằng công cụ tạo ảnh của bạn, rồi lưu file PNG vào đúng chỗ được giao. Không có công cụ đó thì báo rõ, đừng vẽ thay bằng code.\n" : "") +
                (s.Id == "artist" ? "" : PhaseRule(t.Phase)) +
                $"Cuối cùng báo ngắn: đã làm gì, đã kiểm tra gì, còn gì chưa xong.\n\nYÊU CẦU CHUNG CỦA CHỦ ĐẦU TƯ:\n{_request}\n\n" +
                (_design == "" ? "" : $"THIẾT KẾ DỰ ÁN ĐÃ DUYỆT (giữ đúng giao ước ở đây):\n{_design}\n\n") +
                Papers(t.Phase != Phase.Build, t.Phase != Phase.Design, false) + $"PHẦN VIỆC CỦA BẠN: {t.Id}. {t.Title}\n{t.Brief}" +
                (others.Count == 0 ? "" : "\n\nCÁC PHẦN KHÁC CỦA DỰ ÁN (người khác làm):\n" + string.Join("\n", others)) +
                (earlier.Count == 0 ? "" : "\n\nBÁO CÁO CỦA ĐỒNG NGHIỆP LÀM TRƯỚC:\n" + Reports(earlier)) + $"\n\n{Vi}";
        }

        string PhaseRule(Phase phase) => (phase, _slicing) switch
        {
            (Phase.Design, true) =>
                "Đây là bước thiết kế giao diện, giống làm file Photoshop: bàn giao ảnh hoàn chỉnh, chưa cắt, chưa viết code sản phẩm.\n" +
                "- Mỗi màn hình một ảnh thiet-ke/<màn hình>.png ở khổ thật (web: ngang 1440, thêm bản điện thoại <màn hình>-dien-thoai.png ngang 390 khi cần). " +
                "Vẽ bằng công cụ tạo ảnh của bạn. Không có công cụ đó thì dựng một file HTML tạm trong thư mục tạm của hệ thống rồi chụp bằng trình duyệt không giao diện (msedge --headless --screenshot).\n" +
                "- Cạnh mỗi ảnh là thiet-ke/<màn hình>.md: mã màu, phông và cỡ chữ, khoảng cách, bo góc, đổ bóng, các trạng thái (hover, lỗi, rỗng), danh sách thành phần cần cắt, và toàn bộ chữ thật (chữ trong ảnh vẽ có thể sai chính tả).\n" +
                "- Mở ảnh ra xem lại: đủ thành phần, thống nhất với màn hình của đồng nghiệp, chữ đọc được. Chưa đẹp thì vẽ lại.\n",
            (Phase.Design, false) =>
                "Đây là giai đoạn thiết kế giao diện: làm giao diện hoàn chỉnh, có đủ trạng thái và nội dung mẫu, chưa viết xử lý logic. " +
                "Nếu được thì tự mở lên xem, chụp ở khổ điện thoại và máy tính rồi chỉnh; đừng để lại ảnh chụp trong project.\n",
            (Phase.Slice, _) =>
                "Đây là bước cắt giao diện: biến bản thiết kế đã duyệt trong thiet-ke/ thành asset và mockup để kỹ sư chỉ việc dùng lại.\n" +
                "1. Mở từng ảnh thiết kế và ghi chú kèm theo, liệt kê mọi thành phần.\n" +
                "2. Tách từng thành phần thành asset riêng (ảnh, nền, minh hoạ, logo, icon). Chỗ nào đủ nét và không bị chữ đè thì cắt thẳng từ ảnh thiết kế; " +
                "chỗ nào mờ hoặc bị che thì vẽ lại đúng kiểu bằng công cụ tạo ảnh. Cần nền trong suốt thì vẽ trên nền một màu rồi tách nền. Icon đơn giản làm SVG. Không để chữ nằm trong ảnh. Nén ảnh vừa phải.\n" +
                "3. Màu, chữ, khoảng cách, bo góc đặt ở một chỗ dùng chung (biến CSS, resource), không ghi rải rác.\n" +
                "4. Dựng mockup tĩnh từ các asset đó, ngay trong file mà sản phẩm sẽ dùng, đúng id và class trong giao ước, có đủ trạng thái và co giãn theo màn hình. Nút, ô nhập, chữ phải là thành phần thật, không phải ảnh. Chưa viết xử lý logic.\n" +
                "5. Chụp mockup cùng khổ với ảnh thiết kế rồi so từng phần, sửa chỗ lệch. Đừng để lại ảnh chụp trong project.\n" +
                "6. Ghi danh mục vào thiet-ke/asset-<phần của bạn>.md: mỗi asset ở file nào, dùng ở đâu, kích thước, class hoặc biến tương ứng.\n",
            (Phase.Build, true) =>
                "Phòng Thiết kế đã cắt xong giao diện: mockup tĩnh nằm sẵn trong file sản phẩm, danh mục asset ở thiet-ke/asset-*.md. Dùng lại nguyên mockup, class, biến và asset đó; " +
                "bạn chỉ nối dữ liệu và xử lý. Không vẽ lại, không tự đổi màu, chữ, bố cục. Thiếu trạng thái hay asset nào thì làm theo đúng ảnh trong thiet-ke/ và nêu trong báo cáo.\n",
            _ => ""
        };

        // ---- Kiểm định và nghiệm thu ----

        /// <summary>Thiết kế giao diện: các nhà thiết kế làm song song, giám đốc duyệt nội bộ, rồi trình khách. Chưa đạt ở đâu thì sửa rồi duyệt lại từ đó.</summary>
        async Task DesignAsync(List<WorkItem> items)
        {
            board.Stage(CompanyStage.Design);
            await ProduceAsync(items);
            for (var round = 0; ; round++)
            {
                if (_writers.Count == 0) return;
                board.Stage(CompanyStage.DesignReview);
                var verdict = await DirectAsync("D" + ++_designRound, round == 0 ? "Duyệt thiết kế giao diện" : $"Duyệt lại thiết kế lần {round + 1}",
                    "Phòng thiết kế đã làm xong giao diện, chưa có code xử lý. " + (_slicing ? "Bản thiết kế là các ảnh trong thư mục thiet-ke, hãy mở từng ảnh ra xem; duyệt xong sẽ được cắt thành asset và mockup. Chữ trong ảnh sai chính tả không phải là lỗi nếu file ghi chú có chữ đúng. " : "") + "Với tư cách giám đốc kỹ thuật, hãy duyệt thiết kế trước khi giao cho lập trình. " +
                    "Xem file thiết kế và ảnh: có đủ màn hình và trạng thái mà yêu cầu cần không, các màn hình có thống nhất không, có đúng giao ước để lập trình viên nối vào không. " +
                    "Chưa có xử lý logic không phải là lỗi. Trong requirements chỉ ghi những yêu cầu mà thiết kế chưa đáp ứng.",
                    $"{Missing()}BÁO CÁO CỦA PHÒNG THIẾT KẾ:\n{Reports(_reports)}\n\nDIFF:\n{Cut(Shown(await ws.DiffAsync()), 40000)}");
                if (verdict != null) team.Say(verdict.Approve ? "Giám đốc duyệt thiết kế" : "Giám đốc yêu cầu sửa thiết kế", verdict.Reason);
                if (verdict is { Approve: false } && round < Math.Max(1, o.MaxFixRounds))
                {
                    board.Stage(CompanyStage.Design);
                    var before = _reports.Count;
                    await ProduceAsync(Fixes(verdict, "", Phase.Design));
                    if (_reports.Count > before) continue;
                }
                if (verdict is { Approve: true }) _unfinished.Clear();
                if (verdict is { Approve: false })
                    _design += "\n\nGÓP Ý THIẾT KẾ CÒN LẠI CỦA GIÁM ĐỐC (sửa luôn khi lập trình, nếu thuộc phần của bạn):\n" + verdict.Reason + "\n" +
                        string.Join("\n", verdict.Fixes.Select(f => "- " + f.Brief));

                if (team.Approval is not { } ask) return;
                board.SetResult(verdict?.Reason ?? "");
                board.Stage(CompanyStage.DesignApproval);
                team.Say("Trình khách hàng duyệt giao diện", "Phòng Thiết kế đã làm xong giao diện. Công ty chờ bạn duyệt hoặc góp ý rồi mới cắt giao diện và lập trình.");
                var feedback = await ask(board.Current!, ct);
                board.SetResult("");
                if (string.IsNullOrWhiteSpace(feedback)) { team.Say("Khách hàng đã duyệt giao diện", "Chuyển xuống các phòng liên quan làm tiếp."); return; }
                team.Say("Khách hàng góp ý giao diện", feedback);
                var change = await ChangeAsync(feedback, "KHI DUYỆT GIAO DIỆN", "Khách hàng đã xem bản thiết kế giao diện và còn góp ý. Sản phẩm chưa lập trình, nên chỉ giao việc sửa thiết kế.",
                    items.Select(StaffOf).FirstOrDefault(s => s.Id != "artist") ?? _catalog.Find("designer") ?? Fallback);
                board.Stage(CompanyStage.Design);
                await ProduceAsync(Fixes(change, "", Phase.Design));
                round = -1;
            }
        }

        /// <summary>Khách góp ý sau khi đã bắt tay vào làm: giám đốc tiếp nhận và chia việc, phòng phân tích bổ sung hồ sơ nếu yêu cầu thay đổi.</summary>
        async Task<Verdict> ChangeAsync(string feedback, string when, string role, Staff owner, bool director = true)
        {
            Remember(when, feedback);
            Verdict? change = null;
            if (director)
            {
                board.Stage(CompanyStage.Reception);
                change = await DirectAsync(NextId("N"), "Tiếp nhận góp ý và chia việc", role + " Với tư cách giám đốc kỹ thuật, hãy tiếp nhận và chia góp ý thành việc cho nhân viên: decision là fix, mỗi việc một mục trong fixes. " +
                    "scope là true nếu góp ý thêm, bớt hoặc đổi yêu cầu của dự án, khi đó phòng phân tích sẽ bổ sung hồ sơ.", $"GÓP Ý CỦA KHÁCH:\n{feedback}");
                if (change != null) team.Say("Giám đốc tiếp nhận góp ý", change.Reason);
                _replan |= change is { Scope: true };
                if (change is { Scope: true } && _intake != null) _intake = await IntakeAsync(_intake with { Brief = board.Current!.Brief ?? _intake.Brief }, feedback, change.Reason);
            }
            return change is { Fixes.Count: > 0 } ? change : new(false, "", [new("", owner.Id, "Sửa theo góp ý của khách", feedback, false, [], [])], []);
        }

        string Shown(string diff) => ws.Isolated ? Cut(Workspace.SummarizeBinaryDiff(diff), MaxDiffChars) : "(project không có git, hãy đọc trực tiếp các file nêu trong báo cáo)";

        string Missing() => _unfinished.Count == 0 ? ""
            : "VIỆC CHƯA LÀM ĐƯỢC:\n" + string.Join("\n", _unfinished.Select(t => $"- {t.Id}. {t.Title}\n{Cut(t.Brief, 1500)}")) + "\n\n";

        /// <summary>Kiểm thử, nghiệm thu nội bộ, rồi trình khách. Khách góp ý thì sửa, kiểm thử lại và trình lại.</summary>
        async Task<TeamResult> AcceptAsync(WorkPlan plan)
        {
            while (true)
            {
                var r = await CheckAsync(plan);
                if (r.Outcome is not (Outcome.Approved or Outcome.NotReviewed) || team.Approval is not { } ask || task == "") return r;
                board.SetResult(r.Summary);
                board.Stage(CompanyStage.ClientReview);
                team.Say("Trình khách hàng nghiệm thu", r.Summary);
                var feedback = await ask(board.Current!, ct);
                if (string.IsNullOrWhiteSpace(feedback)) return r with { Summary = "Bạn đã nghiệm thu. " + r.Summary };

                team.Say("Khách hàng góp ý sản phẩm", feedback);
                board.SetResult("");
                var change = await ChangeAsync(feedback, "KHI NGHIỆM THU", "Khách hàng đã xem sản phẩm và còn góp ý.", _writers.LastOrDefault() ?? Fallback, plan.Level != Level.Easy);
                board.Stage(CompanyStage.Production);
                var before = _reports.Count;
                await ProduceAsync(Fixes(change, ""));
                if (_reports.Count == before) return new(Outcome.NotApproved, "Chưa làm được theo góp ý của bạn.", NextBrief: feedback);
            }
        }

        async Task<TeamResult> CheckAsync(WorkPlan plan)
        {
            var none = new Dictionary<string, (bool, string)>();
            for (var round = 0; ; round++)
            {
                var diff = await ws.DiffAsync();
                if (ws.Isolated && diff.Length == 0) return new(Outcome.Failed, "Nhân viên không tạo ra thay đổi nào.");
                var shown = Shown(diff);
                board.Stage(CompanyStage.Testing);
                _checkRound++;
                var testing = plan.Level == Level.Easy ? Task.FromResult(new List<string>()) : TestAsync();
                var reviews = await ReviewAsync(plan, shown);
                var tested = await testing;
                var broken = board.Current!.Tests.Where(t => !t.Ok).ToList();
                var failed = reviews.Where(x => !IsApproved(x.Answer.Result.Text)).ToList();
                var names = string.Join(", ", reviews.Select(x => x.Staff.Title));
                var clean = failed.Count == 0 && _unfinished.Count == 0 && broken.Count == 0;

                // Việc dễ mà review đạt thì khỏi cần giám đốc xem lại.
                if (plan.Level == Level.Easy && reviews.Count > 0 && clean)
                {
                    board.Judge(none, true);
                    return new(Outcome.Approved, $"Đã review đạt ({names}).");
                }

                var opinions = string.Join("\n\n", reviews.Select(x => $"### Review code: {x.Staff.Title}\n{Cut(x.Answer.Result.Text, MaxReportChars)}").Concat(tested));
                if (opinions == "") opinions = "(không có ai kiểm định được)";
                board.Stage(CompanyStage.Acceptance);
                var verdict = await JudgeAsync(round, opinions, shown);
                if (verdict != null)
                {
                    team.Say(verdict.Approve ? "Giám đốc nghiệm thu" : "Giám đốc yêu cầu sửa", verdict.Reason);
                    board.Judge(verdict.Checks, verdict.Approve);
                    if (verdict.Approve)
                        return reviews.Count == 0 ? new(Outcome.NotReviewed, "Giám đốc đồng ý, nhưng không có nhân viên nào review được.\n" + verdict.Reason)
                            : new(Outcome.Approved, (failed.Count == 0 ? $"Review đạt ({names}), giám đốc đã nghiệm thu."
                                : $"Giám đốc đã nghiệm thu, dù {string.Join(", ", failed.Select(x => x.Staff.Title))} còn góp ý.") + Score() + "\n" + verdict.Reason);
                }
                else if (clean)
                {
                    if (reviews.Count == 0) return new(Outcome.NotReviewed, "Code đã viết nhưng không ai review được." + Score());
                    board.Judge(none, true);
                    return new(Outcome.Approved, $"Đã review đạt ({names}), giám đốc chưa xem lại được." + Score());
                }

                if (round >= o.MaxFixRounds)
                    return new(Outcome.NotApproved, (_unfinished.Count > 0 ? $"Còn {_unfinished.Count} việc chưa làm được." : "Đã hết số vòng sửa mà vẫn còn góp ý.") + Score(),
                        NextBrief: verdict is { Fixes.Count: > 0 } ? string.Join("\n\n", verdict.Fixes.Select(f => f.Brief)) : null);
                board.Stage(CompanyStage.Production);
                var before = _reports.Count;
                await ProduceAsync(Fixes(verdict, opinions));
                if (_reports.Count == before) return new(Outcome.NotApproved, "Chưa sửa xong góp ý review.");
            }
        }

        string Score() => board.Current!.Tests is { Count: > 0 } t ? $" Kiểm thử đạt {t.Count(x => x.Ok)}/{t.Count} ca." : "";

        /// <summary>Tester viết ca kiểm thử từ tiêu chí nghiệm thu và chạy thật trên bản sao riêng, nên không làm bẩn sản phẩm.</summary>
        async Task<List<string>> TestAsync()
        {
            var tester = _catalog.Find("tester");
            var needs = board.Current!.Brief?.Requirements ?? [];
            if (tester == null || needs.Count == 0) return [];
            var broken = board.Current.Tests.Where(t => !t.Ok).ToList();
            // Nhiều yêu cầu thì chia cho vài tester làm cùng lúc.
            var people = ws.Isolated ? Math.Clamp((needs.Count + 4) / 5, 1, Math.Clamp(o.MaxParallel, 1, 3)) : 1;
            var groups = needs.Select((r, i) => (r, i)).GroupBy(x => x.i * people / needs.Count, x => x.r).Select(g => g.ToList()).ToList();
            async Task<(string Text, List<TestCase> Cases)> One(List<Requirement> part, int i)
            {
                var id = $"V{_checkRound}.{i + 1}";
                board.Add(NewJob(id, (_checkRound == 1 ? "Kiểm thử " : "Kiểm thử lại ") + string.Join(", ", part.Select(r => r.Id)), tester));
                var at = ws;
                try
                {
                    if (ws.Isolated)
                    {
                        at = await ws.OpenDeskAsync();
                        lock (_open) _open.Add(at);
                    }
                    var again = broken.Where(b => part.Any(r => r.Id == b.Req)).ToList();
                    var prompt = "Bạn là Kiểm thử viên (tester) của một công ty phần mềm. Sản phẩm trong thư mục hiện tại đã code xong. " +
                        "Viết các ca kiểm thử từ tiêu chí nghiệm thu dưới đây, gồm cả trường hợp nhập sai và trường hợp biên, rồi chạy thử thật.\n" +
                        (at == ws ? "Chỉ đọc và chạy, không sửa file.\n" : "Đây là bản sao chỉ để thử: bạn được tạo script tạm, nhưng đừng sửa lỗi của sản phẩm, chỉ báo lại.\n") +
                        "Build và chạy test có sẵn nếu có. Trang web thì mở bằng trình duyệt không giao diện (ví dụ msedge --headless) hoặc chạy phần JS bằng node nếu máy có. " +
                        "Ca nào không chạy được thì kiểm tra bằng cách đọc code và ghi rõ điều đó trong note. Dừng mọi tiến trình bạn đã mở. " +
                        "ok là false chỉ khi sản phẩm sai so với tiêu chí; note ghi cách tái hiện, file và dòng.\n\n" +
                        $"TIÊU CHÍ BẠN PHỤ TRÁCH:\n{string.Join("\n", part.Select(r => $"- {r.Id}. {r.Title}: {r.Accept}"))}\n\n" +
                        (again.Count == 0 ? "" : "LỖI LẦN TRƯỚC, PHẢI THỬ LẠI:\n" + string.Join("\n", again.Select(b => $"- {b.Req}: {b.Title}. {b.Note}")) + "\n\n") +
                        $"{Papers(false, false, true)}YÊU CẦU CỦA CHỦ ĐẦU TƯ:\n{_request}\n\nBÁO CÁO CỦA NGƯỜI LÀM:\n{Cut(Reports(_reports), 12000)}\n\n" +
                        "Trả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" +
                        """{"cases":[{"req":"R1","title":"ca kiểm thử","ok":true,"note":""}]}""";
                    if (await AssignAsync(id, Chain(tester).Where(s => at == ws || s.CanWrite), prompt, at, at == ws ? Access.ReadOnly : Access.Write) is not { } x) return ("", []);
                    var cases = ParseTests(x.Answer.Result.Text);
                    var report = cases == null ? x.Answer.Result.Text
                        : string.Join("\n", cases.Select(c => $"- {(c.Ok ? "Đạt" : "LỖI")} {c.Req}: {c.Title}{(c.Note == "" ? "" : ". " + c.Note)}"));
                    board.Update(id, j => j with { Report = report });
                    team.Say($"{x.Person} ({x.Staff.Title}) kiểm thử", report);
                    return ($"### Kiểm thử: {x.Staff.Title} {i + 1}\n{Cut(report, MaxReportChars)}", cases ?? []);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    board.Update(id, j => j with { State = JobState.Failed, Report = e.Message });
                    return ("", []);
                }
            }
            var all = await Task.WhenAll(groups.Select(One));
            board.SetTests(all.SelectMany(x => x.Cases).ToList());
            return all.Select(x => x.Text).Where(t => t != "").ToList();
        }

        List<WorkItem> Fixes(Verdict? verdict, string opinions, Phase phase = Phase.Build)
        {
            _fixRound++;
            var list = verdict?.Fixes ?? [];
            if (list.Count == 0 && _unfinished.Count > 0) list = [.. _unfinished];
            if (list.Count == 0) list = [new("", "", "Sửa theo góp ý", "", false, [], [])];
            var last = _writers.LastOrDefault() ?? Fallback;
            return list.Select((f, i) =>
            {
                var staff = _catalog.Find(f.Staff) is { CanWrite: true } s && s != _catalog.Staff[0] ? s : _catalog.Find(last.EscalateTo) ?? last;
                var from = f.Continues != null && _desks.ContainsKey(f.Continues) ? f.Continues
                    : _desks.LastOrDefault(d => d.Value.Writes && d.Value.Staff == staff).Key;
                return f with
                {
                    Id = $"S{_fixRound}.{i + 1}", Phase = phase, Staff = staff.Id, ReadOnly = false, After = [], Continues = from,
                    Title = f.Title == "" ? "Sửa theo góp ý" : f.Title,
                    Brief = (f.Brief == "" ? "Kiểm tra từng góp ý và sửa những lỗi đúng; góp ý nào sai thì giải thích."
                        : $"CHỈ ĐẠO CỦA GIÁM ĐỐC (làm phần này):\n{f.Brief}") + (opinions == "" ? "" : $"\n\nGÓP Ý CỦA PHÒNG KIỂM ĐỊNH (để tham khảo):\n{opinions}")
                };
            }).ToList();
        }

        async Task<List<(Staff Staff, Answer Answer)>> ReviewAsync(WorkPlan plan, string diff)
        {
            var able = plan.Reviewers.Select(_catalog.Find).OfType<Staff>()
                .Concat(new[] { plan.Level == Level.Hard ? "qa_lead" : "qa", "dev2", "dev" }.Select(_catalog.Find).OfType<Staff>())
                .Concat(_catalog.Staff).Where(s => s.CanReview && o.Available.Contains(s.Agent)).Distinct().ToList();
            var away = able.Where(s => Off(s) != null).ToList();
            able = able.Except(away).ToList();
            // Tốt nhất là khác hãng với mọi người viết. Cả ba hãng đều đã viết thì chọn hãng viết ít nhất.
            var pool = able.Where(s => _writers.All(w => w.Agent != s.Agent)).ToList();
            if (pool.Count == 0 && _writers.Select(w => w.Agent).Distinct().Count() > 1)
                pool = able.OrderBy(s => _writers.Count(w => w.Agent == s.Agent)).ToList();
            // Hãng khác đều nghỉ thì nhờ đồng nghiệp cùng hãng, vẫn hơn là không ai xem lại.
            if (pool.Count == 0 && away.Count > 0)
            {
                pool = able.Where(s => !_writers.Contains(s)).ToList();
                if (pool.Count > 0) team.Say("Review bởi người cùng hãng", "Reviewer của hãng khác đang nghỉ." + Away());
                else pool = away;
            }
            pool = pool.DistinctBy(s => s.Agent).ToList();
            var want = Math.Min(pool.Count, plan.Level == Level.Hard ? Math.Clamp(plan.Reviewers.Count, 1, 2) : 1);

            var prompt = "Review thay đổi của đồng nghiệp. Nhiều người đã làm song song rồi ghép lại, nên hãy xem cả chỗ nối giữa các phần. " +
                "Đọc file liên quan để chắc chắn. Chỉ nêu lỗi thật ảnh hưởng tới kết quả, kèm file và dòng; không bắt lỗi vụn vặt. Không sửa file.\n" +
                $"Dòng cuối cùng phải đúng một trong hai: \"{Pass}\" hoặc \"{Fix}\".\n\n" +
                $"YÊU CẦU CỦA CHỦ ĐẦU TƯ:\n{_request}\n\n{Criteria()}BÁO CÁO CỦA NGƯỜI LÀM:\n{Reports(_reports)}\n\nDIFF:\n{diff}\n\n{Vi}";
            var before = await ws.DiffAsync();
            async Task<(Staff, Answer)?> One(int i, IEnumerable<Staff> who, bool patient = false)
            {
                var id = $"K{_checkRound}.{i + 1}";
                board.Add(NewJob(id, _checkRound == 1 ? "Review code" : $"Review code lần {_checkRound}", pool[Math.Min(i, pool.Count - 1)]));
                if (await AssignAsync(id, who, prompt, ws, Access.ReadOnly, null, patient) is not { } x) return null;
                team.Say($"{x.Person} ({x.Staff.Title}) kiểm định", x.Answer.Result.Text);
                return (x.Staff, x.Answer);
            }
            var first = await Task.WhenAll(pool.Take(want).Select((s, i) => One(i, [s])));
            var ok = first.Where(x => x != null).Select(x => x!.Value).ToList();
            var rest = pool.Skip(want).Concat(pool.Take(want).Where(s => Off(s) != null)).ToList();
            if (ok.Count == 0 && rest.Count > 0 && await One(want, rest, true) is { } extra) ok.Add(extra);
            await team.WarnIfChanged(ws, before);
            return ok;
        }

        string Criteria() => board.Current?.Brief is { Requirements.Count: > 0 } b
            ? "TIÊU CHÍ NGHIỆM THU:\n" + string.Join("\n", b.Requirements.Select(r => $"- {r.Id}. {r.Title}: {r.Accept}")) + "\n\n" : "";

        async Task<Verdict?> JudgeAsync(int round, string opinions, string diff)
        {
            return await DirectAsync(NextId("N"), round == 0 ? "Nghiệm thu nội bộ" : $"Nghiệm thu nội bộ lần {round + 1}",
                "Nhân viên đã làm xong. Với tư cách giám đốc kỹ thuật, hãy quyết định nghiệm thu hay yêu cầu sửa. " +
                "Đối chiếu từng yêu cầu của chủ đầu tư; tự kiểm tra góp ý của người review và lỗi tester báo, bỏ qua góp ý sai hoặc vụn vặt. " +
                "Khi nghiệm thu, reason là báo cáo bàn giao gửi khách, 2-4 câu lời thường: đã có gì, mở hoặc chạy thế nào, cần lưu ý gì.",
                $"{Missing()}BÁO CÁO:\n{Reports(_reports)}\n\nKIỂM ĐỊNH:\n{opinions}\n\nDIFF:\n{Cut(diff, 20000)}");
        }

        Staff Boss => _catalog.Staff[0];

        // ---- Rút kinh nghiệm ----

        /// <summary>Kinh nghiệm hợp với bước và người đang nhận việc.</summary>
        string Experience(string job, Staff s, Pick pick, Staff? owner) => o.Handbook == null || job[0] == 'H' || board.Current!.Stage == CompanyStage.Reception ? "" : o.Handbook.For(job[0] switch
        {
            'K' => "review", 'V' => "test", 'N' or 'D' => "accept",
            'C' => s.Id == "tester" ? "test" : s.Dept == "Phòng Thiết kế" ? "design" : "planning",
            'P' => board.Current.Stage == CompanyStage.Intake ? "analysis" : "planning",
            _ => board.Current.Stage switch { CompanyStage.Design => "design", CompanyStage.Slicing => "slice", _ => "build" }
        }, s.Id, pick.Model, owner == s ? null : owner?.Id);

        /// <summary>Xong dự án: ghi kết quả vào sổ tay, rồi giám đốc họp rút kinh nghiệm và sửa quy trình, nhân sự. Hỏng ở đây không ảnh hưởng tới sản phẩm.</summary>
        public async Task ImproveAsync(TeamResult r)
        {
            if (o.Handbook is not { } book || task == "" || r.Outcome == Outcome.Answered || board.Current is not { } b || b.Jobs.All(j => !j.Planned)) return;
            var id = "";
            try
            {
                var failed = b.Jobs.Where(j => j.State is JobState.Failed or JobState.Blocked).ToList();
                var score = new ProjectScore(DateTimeOffset.Now, Path.GetFileName(ws.ProjectDir), b.Brief?.Name is { Length: > 0 } name ? name : Path.GetFileName(ws.ProjectDir), _level, r.Outcome,
                    TimeSpan.FromTicks(b.Jobs.Sum(j => j.Worked.Ticks)), team.EstimatedUsd, _fixRound, _feedback.Count, b.Tests.Count(t => t.Ok), b.Tests.Count, failed.Count, b.Jobs.Count(j => j.CoverFor != ""), book.Active);
                book.Count(b.Jobs);
                var past = book.ToText();
                book.Record(score);
                // Việc nhỏ trôi chảy thì không có gì để học, khỏi tốn một lượt gọi.
                var smooth = _level == Level.Easy && r.Outcome == Outcome.Approved && _fixRound == 0 && _feedback.Count == 0 && failed.Count == 0;
                var people = Chain(Boss).Where(s => Off(s) == null).ToList();
                if (!o.Improve || smooth || people.Count == 0) return;

                id = NextId("H");
                board.Add(NewJob(id, "Họp rút kinh nghiệm", Boss));
                var prompt = "Dự án vừa kết thúc. Với tư cách Giám đốc kỹ thuật, hãy chủ trì họp rút kinh nghiệm để công ty làm các dự án SAU tốt hơn, rẻ hơn. Chỉ dựa vào số liệu dưới đây và những gì bạn đã biết; đừng đọc lại project, không sửa file.\n\n" +
                    "CÁCH LÀM:\n" +
                    "- Tìm nguyên nhân gốc của những chỗ phải làm lại: việc hỏng, vòng sửa, lỗi kiểm thử, góp ý của khách, người không hợp việc, tốn quá nhiều so với kết quả.\n" +
                    "- So với các dự án trước: thay đổi nào của công ty không giúp ích hoặc gây hại thì ghi mã vào undo. Một dự án chưa đủ kết luận thì để nguyên.\n" +
                    "- Chỉ đề xuất điều dùng được cho nhiều dự án khác nhau. Không ghi tên khách, tên dự án, tên file, đường dẫn, địa chỉ web hay nội dung riêng của dự án này.\n" +
                    "- Công ty phải sống lâu hơn từng AI: vị trí có thể đổi sang hãng hoặc model khác bất cứ lúc nào. Vì vậy viết kinh nghiệm theo công việc và vị trí để người mới đọc là làm được, không nhắc tên AI. " +
                    "Chỉ khi đó là tật riêng của một model thì mới điền model (đúng tên model); quy tắc ấy tự thôi áp dụng khi đổi model.\n" +
                    "- Điều khách thích hoặc không thích, dùng được cho dự án sau, thì ghi vào target client.\n" +
                    "- Mọi mục phải có why là bằng chứng cụ thể trong số liệu. Dự án trôi chảy thì để các danh sách rỗng, đừng bịa ra việc để sửa.\n" +
                    $"- rules: tối đa {Handbook.MaxRuleEdits} mục, mỗi quy tắc một câu làm theo được ngay, dưới {Handbook.MaxText} ký tự. op là add, edit hoặc remove (edit và remove cần id). " +
                    $"target là một bước ({string.Join(", ", Handbook.Stages.Select(s => $"{s.Key}: {s.Value}"))}) hoặc id nhân viên. Mỗi target tối đa {Handbook.MaxPerTarget} quy tắc nên gộp ý trùng nhau.\n" +
                    $"- staff: tối đa {Handbook.MaxStaffEdits} mục. op edit đổi model, effort (low, medium, high), duties hoặc backup của một người; hire tuyển chức vụ mới theo mẫu một người có sẵn (like), id viết thường không dấu; " +
                    "retire cho nghỉ người đã tuyển thêm. Trường không đổi thì để rỗng. Ưu tiên người rẻ nhất vẫn làm tốt. Không đổi được model của giám đốc.\n" +
                    "- Không được bỏ hay làm nhẹ bước khách duyệt, kiểm thử, review và nghiệm thu.\n" +
                    "- summary: 1-3 câu lời thường cho khách: dự án này cho công ty bài học gì.\n\n" +
                    $"KẾT QUẢ DỰ ÁN NÀY:\n{Handbook.Line(score)}\n{Cut(r.Summary, 1500)}\n\n" +
                    "CÁC VIỆC ĐÃ LÀM:\n" + string.Join("\n", b.Jobs.Select(j => FormattableString.Invariant($"- {j.Id}. {j.Title}: {j.Staff}, {j.Model}, {j.State}, {j.Worked.TotalMinutes:0.#} phút") +
                        (j.Usd is { } usd ? FormattableString.Invariant($", ${usd:0.00}") : "") + (j.CoverFor == "" ? "" : $", làm thay {j.CoverFor}") +
                        (j.State is JobState.Failed or JobState.Blocked ? $"\n  Lý do: {Cut(j.Report, 300)}" : ""))) + "\n\n" +
                    (_feedback.Count == 0 ? "" : "KHÁCH ĐÃ GÓP Ý:\n" + string.Join("\n", _feedback.Select(f => "- " + Cut(f, 600))) + "\n\n") +
                    (b.Tests.All(t => t.Ok) ? "" : "KIỂM THỬ CÒN LỖI:\n" + string.Join("\n", b.Tests.Where(t => !t.Ok).Take(12).Select(t => $"- {t.Title}. {Cut(t.Note, 300)}")) + "\n\n") +
                    (b.Jobs.Where(j => j.Id[0] is 'N' or 'D' && j.Report.StartsWith("Yêu cầu sửa")).Select(j => "- " + Cut(j.Report, 500)).ToList() is { Count: > 0 } sent ? "GIÁM ĐỐC ĐÃ YÊU CẦU SỬA:\n" + string.Join("\n", sent) + "\n\n" : "") +
                    $"{past}\nNHÂN SỰ HIỆN CÓ:\n{Roster(o)}\nMODEL CÓ THỂ DÙNG (USD cho 1 triệu token vào/ra):\n" +
                    string.Join("\n", _catalog.Models.Where(m => o.Available.Contains(m.Agent)).Select(m => FormattableString.Invariant($"- {m.Agent} {m.Id}: {m.Input}/{m.Output}. {m.Strength}"))) +
                    "\n\nTrả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" +
                    """{"summary":"","rules":[{"op":"add","id":"","target":"build","model":"","text":"","why":""}],"staff":[{"op":"edit","id":"","like":"","title":"","agent":"","model":"","effort":"","duties":"","backup":[],"why":""}],"undo":[]}""";
                if (await AssignAsync(id, people, prompt, ws, Access.ReadOnly, Led(prompt), false, false) is not { } x) return;
                if (ParseImprovement(x.Answer.Result.Text) is not { } plan) { board.Update(id, j => j with { State = JobState.Failed, Report = "Câu trả lời không đúng định dạng." }); return; }
                var skipped = new List<string>();
                var made = await book.ApplyAsync(score.Name, plan, skipped);
                var text = plan.Summary + (made.Count == 0 ? "\n\nChưa cần thay đổi gì trong quy trình và nhân sự." : "\n\n**Công ty đã tự thay đổi**\n" + string.Join("\n", made.Select(c => "- " + Handbook.Line(c)))) +
                    (skipped.Count == 0 ? "" : "\n\n**Đề xuất không được nhận**\n" + string.Join("\n", skipped.Select(s => "- " + s)));
                board.Update(id, j => j with { Report = text });
                board.Write("Rút kinh nghiệm", x.Staff.Title, text);
                team.Say("Công ty rút kinh nghiệm", text);
            }
            catch (OperationCanceledException) { /* sản phẩm đã xong, chỉ bỏ dở cuộc họp */ }
            catch (Exception e)
            {
                if (id != "") board.Update(id, j => j with { State = JobState.Failed, Activity = "", Report = e.Message });
                team.Say("Chưa rút kinh nghiệm được", e.Message);
            }
        }

        void Lead(Staff who, Answer answer, string person)
        {
            _led[who.Id] = answer;
            var acting = who == Boss ? "" : who.Id;
            if (acting != _acting)
                team.Say(acting == "" ? $"{Boss.Title} đi làm lại, nhận lại việc" : $"{person} ({who.Title}) tạm quyền {Boss.Title}", acting == "" ? "" : Away().Trim());
            _acting = acting;
        }

        /// <summary>Giám đốc duyệt hoặc chia việc sửa.</summary>
        async Task<Verdict?> DirectAsync(string id, string title, string role, string facts)
        {
            board.Add(NewJob(id, title, Boss));
            string Ask(bool fresh) => role + " Bạn không tự sửa file.\n" +
                "Nếu cần sửa, chia thành các phần độc lập trong fixes để nhiều người sửa cùng lúc, không sửa cùng một file; ít việc thì một phần là đủ. " +
                "Chọn người rẻ nhất sửa được. Người cũ sửa tiếp thì rẻ vì còn nhớ việc: ghi mã việc cũ của họ vào task. Việc vượt sức họ thì giao cho người giỏi hơn.\n\n" +
                (fresh || Away() != "" ? $"NHÂN SỰ:\n{Roster(o)}\n" : "") +
                $"YÊU CẦU CỦA CHỦ ĐẦU TƯ:\n{_request}\n\n" + (fresh && _design != "" ? $"THIẾT KẾ DỰ ÁN ĐÃ DUYỆT:\n{_design}\n\n" : "") + $"{Criteria()}{facts}\n\n" +
                "Trả về đúng một khối JSON, nội dung bằng tiếng Việt, không thêm gì khác:\n" +
                """{"decision":"approve|fix","reason":"lý do ngắn","requirements":[{"id":"R1","ok":true,"note":"nếu chưa đạt thì vì sao"}],"fixes":[{"staff":"id","title":"","brief":"cần sửa gì","task":"mã việc cũ nếu người cũ sửa tiếp"}],"scope":false}""";
            // Người đang nắm việc: giám đốc, hoặc người tạm quyền khi giám đốc nghỉ.
            var lead = Off(Boss) == null ? Boss : _catalog.Find(_acting) is { } acting && Off(acting) == null ? acting : Boss;
            var resume = _led.GetValueOrDefault(lead.Id) is not { Result.SessionId: not null } last ? null
                : new Resume(new() { Space = ws, Staff = lead, Person = "", Last = last }, Ask(false));
            var a = await AssignAsync(id, Chain(Boss), Ask(true), ws, Access.ReadOnly, resume);
            if (a is { } x)
            {
                Lead(x.Staff, x.Answer, x.Person);
                if (ParseVerdict(x.Answer.Result.Text) is { } v)
                {
                    board.Update(id, j => j with { Report = (v.Approve ? "Duyệt. " : "Yêu cầu sửa. ") + v.Reason });
                    return v;
                }
            }
            board.Update(id, j => j with { State = JobState.Failed });
            team.Say("Giám đốc không đưa ra được quyết định", a == null ? "" : "Câu trả lời không đúng định dạng.");
            return null;
        }
    }
}
