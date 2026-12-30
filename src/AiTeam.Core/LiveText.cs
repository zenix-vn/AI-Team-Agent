using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

/// <summary>Làm gọn dòng hoạt động của từng AI để người đọc theo dõi được.</summary>
public static class LiveText
{
    /// <summary>Bỏ phần gọi shell bao quanh lệnh thật.</summary>
    public static string Tool(string text) => Regex.Replace(
        text.Replace("command_execution ", "Chạy: ").Replace("image_generation", "Đang vẽ ảnh").Replace("view_image", "Đang xem ảnh").Replace("web_search ", "Tìm trên web: "), @"(?i)""?[^""\s:]*:?[^""]*?(?:pwsh|powershell|bash|cmd)(?:\.exe)?""?\s+(?:-NoProfile\s+)?(?:-Command|-lc|-c|/c)\s+", "");

    /// <summary>Đổi dòng kết luận dành cho app thành câu cho người đọc.</summary>
    public static string Verdict(string text) => Regex.Replace(text, @"(?im)^[ \t*]*KET_LUAN:[ \t]*(DAT|CAN_SUA)[ \t*]*(?=\r?$)",
        m => m.Groups[1].Value.Equals("DAT", StringComparison.OrdinalIgnoreCase) ? "**Kết luận: đạt**" : "**Kết luận: cần sửa**");

    /// <summary>Giám đốc trả lời bằng JSON cho app đọc; đổi thành chữ thường cho người đọc.</summary>
    public static string Message(string text)
    {
        int a = text.IndexOf('{'), b = text.LastIndexOf('}');
        if (a < 0 || b <= a) return text;
        try
        {
            using var doc = JsonDocument.Parse(text[a..(b + 1)]);
            var j = doc.RootElement;
            string S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var sb = new StringBuilder();
            void Add(string line) { if (line.Trim() != "") sb.AppendLine(line); }
            if (j.TryGetProperty("decision", out _))
            {
                Add(S(j, "decision") == "approve" ? "Quyết định: nghiệm thu" : "Quyết định: yêu cầu sửa");
                Add(S(j, "reason"));
                if (S(j, "brief") != "") Add($"Giao cho {S(j, "staff")}:\n{S(j, "brief")}");
            }
            else if (j.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
            {
                Add(S(j, "summary"));
                Add(S(j, "answer"));
                foreach (var t in tasks.EnumerateArray()) Add($"• {S(t, "title")} ({S(t, "staff")})");
            }
            else return text;
            return text[..a].Replace("```json", "").TrimEnd() + "\n" + sb;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return text; }
    }
}
