using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace AiTeam.Core;

public enum AgentKind { Claude, Codex, Gemini }

/// <summary>ReadOnly: đọc và góp ý. Write: sửa file trong thư mục làm việc và chạy lệnh trong giới hạn của từng CLI.</summary>
public enum Access { ReadOnly, Write }

public enum EventKind { Text, Tool, Info, Error }

public record AgentEvent(EventKind Kind, string Text);

public record AgentRequest(string Prompt, string WorkDir, Access Access, string? Model = null, string? SessionId = null, string? Effort = null);

public record AgentResult(bool Ok, string Text, string? SessionId, string? Error)
{
    public Usage Usage { get; init; } = Usage.Zero;
    /// <summary>Hạn mức mà CLI báo kèm, null nếu không có.</summary>
    public IReadOnlyList<LimitWindow>? Limits { get; init; }
}

public interface IAgentRunner
{
    Task<AgentResult> RunAsync(AgentKind agent, AgentRequest request, Action<AgentEvent> onEvent, CancellationToken ct);
}

public static class CliLocator
{
    public static string Name(AgentKind k) => k switch
    {
        AgentKind.Claude => "Claude",
        AgentKind.Codex => "ChatGPT (Codex)",
        _ => "Gemini (Antigravity)"
    };

    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string? Find(AgentKind k) => k switch
    {
        AgentKind.Claude => OnPath("claude.exe")
            ?? Existing(Path.Combine(Home, ".local", "bin", "claude.exe"))
            ?? Newest(Path.Combine(Roaming, "Claude", "claude-code"), "*", "claude.exe")
            ?? Newest(Path.Combine(Home, ".vscode", "extensions"), "anthropic.claude-code-*", @"resources\native-binary\claude.exe"),
        AgentKind.Codex => OnPath("codex.exe") ?? CodexFromStoreApp(),
        _ => OnPath("agy.exe") ?? Existing(Path.Combine(Local, "agy", "bin", "agy.exe"))
    };

    static string? Existing(string p) => File.Exists(p) ? p : null;

    static string? OnPath(string exe)
    {
        // Đọc lại PATH từ registry để thấy CLI vừa cài mà không phải mở lại app.
        var all = string.Join(';',
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine));
        foreach (var dir in all.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(dir)) continue;
            var p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static Version VersionIn(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"\d+(\.\d+){1,3}");
        return m.Success && Version.TryParse(m.Value, out var v) ? v : new Version(0, 0);
    }

    static string? Newest(string root, string pattern, string relative)
    {
        if (!Directory.Exists(root)) return null;
        return Directory.GetDirectories(root, pattern)
            .OrderByDescending(d => VersionIn(Path.GetFileName(d)))
            .Select(d => Path.Combine(d, relative))
            .FirstOrDefault(File.Exists);
    }

    static string? CodexFromStoreApp()
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        if (key == null) return null;
        foreach (var name in key.GetSubKeyNames().Where(n => n.StartsWith("OpenAI.Codex_"))
                     .OrderByDescending(VersionIn))
        {
            using var pkg = key.OpenSubKey(name);
            if (pkg?.GetValue("PackageRootFolder") is string root)
            {
                var exe = Path.Combine(root, "app", "resources", "codex.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        return null;
    }

    public static string[] StatusArgs(AgentKind k) => k switch
    {
        AgentKind.Claude => ["auth", "status"],
        AgentKind.Codex => ["login", "status"],
        _ => ["login", "--status"]
    };

    public static string[] LoginArgs(AgentKind k) => k == AgentKind.Claude ? ["auth", "login"] : ["login"];

    public static async Task<bool> IsLoggedInAsync(AgentKind k, string exe)
    {
        try
        {
            var (code, text) = await CliRunner.CaptureAsync(exe, StatusArgs(k), TimeSpan.FromSeconds(20));
            return code == 0 && !text.Contains("\"loggedIn\": false");
        }
        catch { return false; }
    }
}

/// <summary>Kết quả gom dần từ luồng JSON của một CLI.</summary>
public class StreamState
{
    public string? SessionId;
    public string? FinalText;
    public string? Error;
    /// <summary>Cộng dồn từ đầu phiên, kể cả các lượt trước khi resume (cả ba CLI đều báo như vậy).</summary>
    public Usage Total = Usage.Zero;
    public bool Completed;
    /// <summary>Bước gần nhất là công cụ bị lỗi. Kèm denied_actions nghĩa là agy bỏ dở lượt vì bị từ chối quyền.</summary>
    public bool LastStepFailed;
    public bool CutOffByDenial;
    public readonly StringBuilder AllText = new();
    public List<LimitWindow>? Limits;
    /// <summary>Lỗi CLI báo dọc đường, dùng khi nó thoát mà không nói lý do.</summary>
    public string? Trouble;
}

public static class StreamParser
{
    public static IEnumerable<AgentEvent> Parse(AgentKind kind, string line, StreamState s)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return [];
        try
        {
            using var doc = JsonDocument.Parse(line);
            var list = new List<AgentEvent>();
            switch (kind)
            {
                case AgentKind.Claude: Claude(doc.RootElement, s, list); break;
                case AgentKind.Codex: Codex(doc.RootElement, s, list); break;
                default: Agy(doc.RootElement, s, list); break;
            }
            return list;
        }
        catch (JsonException) { return []; }
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString()
                : v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : v.GetRawText()
            : null;

    static long Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;

    static string Short(string? t, int n = 220)
    {
        t = (t ?? "").ReplaceLineEndings(" ").Trim();
        return t.Length <= n ? t : t[..n] + "…";
    }

    static void Claude(JsonElement r, StreamState s, List<AgentEvent> o)
    {
        s.SessionId = Str(r, "session_id") ?? s.SessionId;
        switch (Str(r, "type"))
        {
            case "assistant":
                // Bỏ qua lời của subagent, chỉ lấy lời của agent chính.
                if (Str(r, "parent_tool_use_id") != null) return;
                if (!r.TryGetProperty("message", out var m) || !m.TryGetProperty("content", out var content)
                    || content.ValueKind != JsonValueKind.Array) return;
                foreach (var b in content.EnumerateArray())
                {
                    if (Str(b, "type") == "text" && Str(b, "text") is { Length: > 0 } t)
                    {
                        s.AllText.AppendLine(t);
                        o.Add(new(EventKind.Text, t + "\n"));
                    }
                    else if (Str(b, "type") == "tool_use")
                    {
                        b.TryGetProperty("input", out var i);
                        var d = Str(i, "command") ?? Str(i, "file_path") ?? Str(i, "pattern") ?? Str(i, "description");
                        o.Add(new(EventKind.Tool, $"{Str(b, "name")} {Short(d)}"));
                    }
                }
                break;
            case "rate_limit_event":
                if (r.TryGetProperty("rate_limit_info", out var info)) s.Limits = ClaudeLimits(info);
                break;
            case "result":
                s.Completed = true;
                // "usage" chỉ tính lượt này, còn modelUsage và total_cost_usd cộng dồn cả phiên.
                if (r.TryGetProperty("modelUsage", out var mu) && mu.ValueKind == JsonValueKind.Object)
                {
                    foreach (var one in mu.EnumerateObject().Select(x => x.Value))
                        s.Total += new Usage(Num(one, "inputTokens") + Num(one, "cacheCreationInputTokens"),
                            Num(one, "cacheReadInputTokens"), Num(one, "outputTokens"), null);
                    if (r.TryGetProperty("total_cost_usd", out var usd) && usd.TryGetDouble(out var d2)) s.Total = s.Total with { Usd = d2 };
                }
                var err = r.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True;
                if (err) s.Error = Str(r, "result") ?? Str(r, "errors") ?? Str(r, "subtype") ?? "Claude báo lỗi";
                else s.FinalText = Str(r, "result");
                break;
        }
    }

    static List<LimitWindow> ClaudeLimits(JsonElement info)
    {
        static LimitWindow One(string kind, JsonElement w)
        {
            DateTimeOffset? reset = Num(w, "resetsAt") is > 0 and var unix ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
            var used = w.TryGetProperty("utilization", out var u) && u.TryGetDouble(out var d) ? d : 0;
            var blocked = Str(w, "status") == "rejected" && Str(w, "isUsingOverage") != "true";
            // "seven_day_opus" là hạn mức tuần tính riêng cho Opus.
            var model = new[] { "opus", "sonnet", "haiku" }.FirstOrDefault(kind.Contains);
            return new(kind.StartsWith("five_hour") ? "5 giờ" : kind.StartsWith("seven_day") ? "tuần" : kind, blocked ? 1 : used, reset, model, blocked);
        }
        var list = info.TryGetProperty("unifiedWindows", out var all) && all.ValueKind == JsonValueKind.Object
            ? all.EnumerateObject().Where(w => w.Value.ValueKind == JsonValueKind.Object).Select(w => One(w.Name, w.Value)).ToList() : [];
        if (!list.Any(w => w.Blocked) && Str(info, "rateLimitType") is { } type && One(type, info) is var main && (main.Blocked || list.Count == 0)) list.Add(main);
        return list;
    }

    static void Codex(JsonElement r, StreamState s, List<AgentEvent> o)
    {
        switch (Str(r, "type"))
        {
            case "thread.started": s.SessionId = Str(r, "thread_id"); break;
            case "turn.completed":
                s.Completed = true;
                if (r.TryGetProperty("usage", out var xu))
                    s.Total = new(Num(xu, "input_tokens") - Num(xu, "cached_input_tokens"), Num(xu, "cached_input_tokens"), Num(xu, "output_tokens"), null);
                break;
            case "turn.failed":
                s.Error = r.TryGetProperty("error", out var e) ? Str(e, "message") ?? e.GetRawText() : "Codex báo lỗi";
                break;
            case "error":
                // Có thể chỉ là lỗi mạng tạm thời mà Codex tự thử lại; kết quả cuối do turn.* quyết định.
                s.Trouble = Str(r, "message");
                o.Add(new(EventKind.Info, Short(s.Trouble, 500)));
                break;
            case "item.started" or "item.completed":
                if (!r.TryGetProperty("item", out var it)) return;
                var done = Str(r, "type") == "item.completed";
                var type = Str(it, "type");
                if (type == "agent_message")
                {
                    if (!done) return;
                    var t = Str(it, "text") ?? "";
                    s.AllText.AppendLine(t);
                    s.FinalText = t;
                    o.Add(new(EventKind.Text, t + "\n"));
                }
                else if (type == "error") o.Add(new(EventKind.Info, Short(Str(it, "message"), 500)));
                else if (type == "file_change") { if (done) o.Add(new(EventKind.Tool, "Sửa file " + Short(Str(it, "changes")))); }
                else if (type != "reasoning" && !done)
                    o.Add(new(EventKind.Tool, $"{Str(it, "tool") ?? type} {Short(Str(it, "command") ?? Str(it, "query"))}"));
                break;
        }
    }

    static void Agy(JsonElement r, StreamState s, List<AgentEvent> o)
    {
        s.SessionId = Str(r, "conversation_id") ?? s.SessionId;
        switch (Str(r, "event"))
        {
            case "step_update":
                if (!r.TryGetProperty("step_update", out var u)) return;
                if (Str(u, "step_type") is "agent_response" or "tool")
                    s.LastStepFailed = Str(u, "step_type") == "tool" && Str(u, "state") == "ERROR";
                if (Str(u, "step_type") == "agent_response" && Str(u, "text_delta") is { Length: > 0 } d)
                {
                    s.AllText.Append(d);
                    o.Add(new(EventKind.Text, d));
                }
                else if (Str(u, "step_type") == "tool" && Str(u, "state") == "DONE")
                {
                    u.TryGetProperty("tool_info", out var ti);
                    o.Add(new(EventKind.Tool, $"{Str(u, "tool_name")} {Short(Str(ti, "parameters"))}"));
                }
                else if (s.LastStepFailed)
                    o.Add(new(EventKind.Info, $"{Str(u, "tool_name")} không chạy được"));
                break;
            case "result":
                if (!r.TryGetProperty("result", out var res)) return;
                s.Completed = true;
                s.SessionId = Str(res, "conversation_id") ?? s.SessionId;
                if (res.TryGetProperty("usage", out var gu))
                    s.Total = new(Num(gu, "input_tokens"), Num(gu, "cache_read_tokens"), Num(gu, "output_tokens"), null);
                s.CutOffByDenial = s.LastStepFailed && res.TryGetProperty("denied_actions", out var da)
                    && da.ValueKind == JsonValueKind.Array && da.GetArrayLength() > 0;
                if (Str(res, "status") == "SUCCESS") s.FinalText = Str(res, "response");
                else s.Error = Str(res, "error") ?? Str(res, "response") ?? Str(res, "status") ?? "Antigravity báo lỗi";
                break;
        }
    }
}

public class CliRunner(Func<AgentKind, string?> locate) : IAgentRunner
{
    /// <summary>
    /// Bỏ API key khỏi môi trường để CLI dùng đúng gói thuê bao đã đăng nhập, không lặng lẽ tính tiền API.
    /// Bỏ cả biến của phiên Claude Code/Codex đang mở app này.
    /// </summary>
    public static bool ShouldDropEnv(string name)
    {
        name = name.ToUpperInvariant();
        return name is "ANTHROPIC_API_KEY" or "ANTHROPIC_AUTH_TOKEN" or "ANTHROPIC_BASE_URL"
                or "OPENAI_API_KEY" or "OPENAI_BASE_URL" or "CODEX_API_KEY"
                or "GEMINI_API_KEY" or "GOOGLE_API_KEY" or "CLAUDECODE"
            || name.StartsWith("CLAUDE_CODE_");
    }

    public static ProcessStartInfo BaseStart(string exe, string workDir)
    {
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8
        };
        foreach (var k in psi.Environment.Keys.Where(ShouldDropEnv).ToList()) psi.Environment.Remove(k);
        return psi;
    }

    /// <summary>agy gộp mức suy luận vào tên model, ví dụ gemini-helium-low.</summary>
    public static string ModelArg(AgentKind kind, string model, string? effort) =>
        kind == AgentKind.Gemini && effort != null ? $"{model}-{effort}" : model;

    public static async Task<(int Code, string Out)> CaptureAsync(string exe, string[] args, TimeSpan timeout)
    {
        var psi = BaseStart(exe, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { p.Kill(true); return (-1, ""); }
        await e;
        return (p.ExitCode, await o);
    }

    public static List<string> BuildArgs(AgentKind kind, AgentRequest q)
    {
        var a = new List<string>();
        var write = q.Access == Access.Write;
        switch (kind)
        {
            case AgentKind.Claude:
                // strict-mcp-config: agent không đụng tới Gmail/Drive... đã nối trong tài khoản.
                a.AddRange(["-p", "--output-format", "stream-json", "--verbose", "--strict-mcp-config", "--permission-prompts", "none"]);
                if (write) a.AddRange(["--permission-mode", "auto"]);
                else a.AddRange(["--permission-mode", "dontAsk", "--tools", "Read,Glob,Grep"]);
                if (!string.IsNullOrWhiteSpace(q.Model)) a.AddRange(["--model", q.Model]);
                if (q.Effort != null) a.AddRange(["--effort", q.Effort]);
                if (q.SessionId != null) a.AddRange(["--resume", q.SessionId]);
                break;
            case AgentKind.Codex:
                a.Add("exec");
                if (q.SessionId != null) a.Add("resume");
                a.AddRange(["--json", "--skip-git-repo-check", "-c", "approval_policy=\"never\"",
                    "-c", $"sandbox_mode=\"{(write ? "workspace-write" : "read-only")}\"",
                    // Thiếu dòng này thì trên Windows quyền ghi bị hạ xuống chỉ đọc.
                    "-c", "windows.sandbox=\"unelevated\""]);
                if (!string.IsNullOrWhiteSpace(q.Model)) a.AddRange(["-m", q.Model]);
                if (q.Effort != null) a.AddRange(["-c", $"model_reasoning_effort=\"{q.Effort}\""]);
                if (q.SessionId != null) a.Add(q.SessionId);
                a.Add("-");
                break;
            default:
                a.AddRange(["--input-format", "stream-json", "--output-format", "stream-json",
                    // Không dùng server chung, để Dừng là tắt hẳn.
                    "--no-server", "--mode", write ? "auto" : "plan"]);
                if (!string.IsNullOrWhiteSpace(q.Model)) a.AddRange(["--model", ModelArg(kind, q.Model, q.Effort)]);
                if (q.SessionId != null) a.AddRange(["--conversation", q.SessionId]);
                break;
        }
        return a;
    }

    public static string BuildStdin(AgentKind kind, string prompt) => kind == AgentKind.Gemini
        ? JsonSerializer.Serialize(new { @event = "user", message = new { content = prompt } }) + "\n"
        : prompt;

    public const string GeminiReadOnlyRule =
        "Quy tắc: chỉ dùng công cụ read_file. Không dùng run_command, không gọi subagent, không tạo file kế hoạch. " +
        "Đưa toàn bộ câu trả lời vào tin nhắn cuối.\n\n";
    const int MaxDenialRetries = 2;

    public async Task<AgentResult> RunAsync(AgentKind agent, AgentRequest q, Action<AgentEvent> onEvent, CancellationToken ct)
    {
        var readOnlyGemini = agent == AgentKind.Gemini && q.Access == Access.ReadOnly;
        // Ở chế độ đọc agy không có công cụ liệt kê thư mục, nên app gửi sẵn danh sách file.
        if (readOnlyGemini)
            q = q with { Prompt = GeminiReadOnlyRule + $"DANH SÁCH FILE TRONG {q.WorkDir}:\n{await Workspace.ListFilesAsync(q.WorkDir)}\n\n{q.Prompt}" };
        var used = Usage.Zero;
        for (var attempt = 0; ; attempt++)
        {
            var (r, denied) = await RunOnceAsync(agent, q, onEvent, ct);
            used += r.Usage;
            r = r with { Usage = used };
            if (!denied) return r;
            if (attempt >= MaxDenialRetries || r.SessionId == null)
                return r with { Ok = false, Error = "Dừng giữa chừng vì cần một quyền không được cấp." };
            onEvent(new(EventKind.Info, "Bị từ chối quyền, yêu cầu làm tiếp trong phạm vi cho phép"));
            q = q with
            {
                SessionId = r.SessionId,
                Prompt = (readOnlyGemini ? GeminiReadOnlyRule : "") +
                    "Hành động vừa rồi không được phép. Đừng thử lại và đừng tìm cách lách. " +
                    "Hoàn thành phần còn lại của yêu cầu ban đầu trong phạm vi cho phép, đúng định dạng đã yêu cầu, và nêu rõ phần nào không làm được."
            };
        }
    }

    // Tổng đã ghi nhận của từng phiên, để lượt resume chỉ tính phần mới.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Usage> _sessionTotals = new();

    Usage NewUsage(StreamState s)
    {
        if (s.SessionId == null || !s.Completed) return Usage.Zero;
        var before = _sessionTotals.GetValueOrDefault(s.SessionId, Usage.Zero);
        _sessionTotals[s.SessionId] = s.Total;
        return s.Total - before;
    }

    async Task<(AgentResult Result, bool Denied)> RunOnceAsync(AgentKind agent, AgentRequest q, Action<AgentEvent> onEvent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exe = locate(agent);
        if (exe == null) return (new(false, "", null, $"Chưa cài CLI của {CliLocator.Name(agent)}"), false);
        var psi = BaseStart(exe, q.WorkDir);
        foreach (var arg in BuildArgs(agent, q)) psi.ArgumentList.Add(arg);

        var state = new StreamState();
        var stderr = new StringBuilder();
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Exception ex) { return (new(false, "", null, "Không chạy được CLI: " + ex.Message), false); }
        using (p)
        using (ct.Register(() => { try { p.Kill(true); } catch { /* đã thoát */ } }))
        {
            var errTask = Task.Run(async () =>
            {
                while (await p.StandardError.ReadLineAsync() is { } l)
                    if (stderr.Length < 20000) stderr.AppendLine(l);
            });
            try
            {
                await p.StandardInput.WriteAsync(BuildStdin(agent, q.Prompt));
                p.StandardInput.Close();
            }
            catch (IOException) { /* CLI thoát sớm: lý do nằm ở stderr */ }

            while (await p.StandardOutput.ReadLineAsync() is { } line)
                foreach (var ev in StreamParser.Parse(agent, line, state)) onEvent(ev);
            await errTask;
            await p.WaitForExitAsync();
        }
        ct.ThrowIfCancellationRequested();

        var usage = NewUsage(state);
        var limits = agent == AgentKind.Codex && state.SessionId != null ? CodexLimits.Read(state.SessionId) : state.Limits;
        var text = (state.FinalText ?? state.AllText.ToString()).Trim();
        if (state.Error == null && state.Completed && text.Length > 0)
            return (new(true, text, state.SessionId, null) { Usage = usage, Limits = limits }, state.CutOffByDenial);
        var error = state.Error ?? state.Trouble ?? (stderr.Length > 0 ? stderr.ToString().Trim() : "CLI kết thúc mà không trả lời");
        return (new(false, text, state.SessionId, error) { Usage = usage, Limits = limits }, state.Error == null && state.CutOffByDenial);
    }

}
