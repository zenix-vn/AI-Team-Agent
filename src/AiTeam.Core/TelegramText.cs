using System.Text;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

/// <summary>Soạn nội dung gửi qua Telegram từ hồ sơ công ty.</summary>
public static partial class TelegramText
{
    /// <summary>Telegram nhận tối đa 4096 ký tự một tin, tính sau khi bỏ thẻ; chừa chỗ cho chắc.</summary>
    public const int Limit = 3600;

    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex Bold();
    [GeneratedRegex("`([^`]+)`")] private static partial Regex Code();
    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(.*?)\s*#*$")] private static partial Regex Head();

    /// <summary>Đổi một dòng Markdown sang HTML của Telegram. Thẻ luôn đóng trong cùng dòng nên cắt theo dòng không làm hỏng.</summary>
    static string Line(string line)
    {
        // Telegram chỉ cần ba ký tự này; HtmlEncode đổi cả chữ có dấu.
        var text = line.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        if (Head().Match(text) is { Success: true } h) return $"<b>{h.Groups[1].Value.Replace("**", "").Replace("`", "")}</b>";
        // Giữ nguyên phần trong dấu `…`, kể cả khi bên trong có **.
        var made = new StringBuilder();
        var at = 0;
        foreach (Match m in Code().Matches(text))
        {
            made.Append(Bold().Replace(text[at..m.Index], "<b>$1</b>")).Append($"<code>{m.Groups[1].Value}</code>");
            at = m.Index + m.Length;
        }
        return made.Append(Bold().Replace(text[at..], "<b>$1</b>")).ToString();
    }

    /// <summary>Telegram không có bảng: mỗi hàng thành một dòng "• ô đầu: các ô sau", bỏ hàng tiêu đề.</summary>
    static IEnumerable<string> Flat(string[] lines)
    {
        static bool Row(string l) => l.TrimStart().StartsWith('|') && l.TrimEnd().EndsWith('|') && l.Trim().Length > 2;
        static bool Rule(string l) => Row(l) && l.All(c => c is '|' or '-' or ':' or ' ');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!Row(lines[i])) { yield return lines[i]; continue; }
            if (Rule(lines[i]) || i + 1 < lines.Length && Rule(lines[i + 1])) continue;
            var cells = lines[i].Trim().Trim('|').Split('|').Select(c => c.Trim()).Where(c => c != "").ToList();
            if (cells.Count > 0) yield return "• " + cells[0] + (cells.Count > 1 ? ": " + string.Join(", ", cells.Skip(1)) : "");
        }
    }

    /// <summary>Chia một văn bản Markdown thành nhiều tin. Quá số tin cho phép thì cắt và ghi rõ là còn nữa.</summary>
    public static List<string> Pages(string markdown, int max = 3)
    {
        var lines = Flat(markdown.Replace("\r", "").Trim().Split('\n')).SelectMany(l => l.Length <= 900 ? [l] : l.Chunk(900).Select(c => new string(c)));
        var pages = new List<string>();
        var page = new StringBuilder();
        var size = 0;
        foreach (var l in lines)
        {
            if (size + l.Length + 1 > Limit)
            {
                pages.Add(page.ToString().Trim());
                (page, size) = (new(), 0);
                if (pages.Count == max) { pages[^1] += "\n\n<i>Còn nữa, xem đủ trên máy tính.</i>"; return pages; }
            }
            page.Append(Line(l)).Append('\n');
            size += l.Length + 1;
        }
        if (page.ToString().Trim() is { Length: > 0 } last) pages.Add(last);
        return pages;
    }

    /// <summary>Báo khi công ty sang bước mới; null nếu không có gì đáng báo.</summary>
    public static string? Step(CompanyBoard? old, CompanyBoard now)
    {
        if (old?.PausedUntil == null && now.PausedUntil is { } open)
            return $"😴 Mọi AI đều hết hạn mức hoặc mất liên lạc. Công ty nghỉ, mở lại khoảng **{open.ToLocalTime():HH:mm dd/MM}** rồi tự làm tiếp. Cứ để app chạy.";
        if (old?.PausedUntil != null && now.PausedUntil == null && now.Stage != CompanyStage.Stopped) return "☀️ Công ty đã mở cửa lại và đang làm tiếp.";
        if (old?.Stage == now.Stage) return null;
        // Bước nội bộ và bước chờ khách đã có tin riêng thì không báo thêm.
        var text = now.Stage switch
        {
            CompanyStage.Intake => "📋 Phòng Phân tích đang phân tích yêu cầu.", CompanyStage.Planning => "📐 Giám đốc đang thiết kế dự án.",
            CompanyStage.Briefing => "🗂 Các phòng ban đang phân tích phần của mình.",
            CompanyStage.Design when old?.Stage != CompanyStage.DesignReview => "🎨 Phòng Thiết kế đang làm giao diện.",
            CompanyStage.Slicing => "✂️ Đang cắt giao diện.", CompanyStage.Production => "💻 Phòng Kỹ thuật đang lập trình.",
            CompanyStage.Testing => "🔎 Đang kiểm thử.", _ => null
        };
        return text == null ? null : $"{text} ({now.Percent}%)";
    }

    /// <summary>Hồ sơ gửi kèm khi công ty trình khách.</summary>
    public static string Dossier(CompanyBoard b)
    {
        var t = new StringBuilder();
        if (b.Stage == CompanyStage.Approval)
        {
            var again = b.Docs?.GroupBy(d => d.Title).Select(g => g.Last()).Where(d => d.Change != "").ToList() ?? [];
            t.Append($"# 📋 {(again.Count > 0 ? "Đã bổ sung theo góp ý" : "Hồ sơ dự án")}{(b.Brief?.Name is { Length: > 0 } n ? ": " + n : "")}\n");
            foreach (var d in again) t.Append($"**{d.Title}, bản {d.Version}**\n{d.Change}\n\n");
            if (b.Brief is { } brief)
            {
                t.Append(brief.Description + "\n");
                if (brief.Requirements.Count > 0) t.Append("\n# Yêu cầu\n" + string.Join("\n", brief.Requirements.Select(r => $"• **{r.Id}.** {r.Title}")) + "\n");
                if (brief.Assumptions.Count > 0) t.Append("\n# Công ty tự quyết vì bạn chưa nói rõ\n" + string.Join("\n", brief.Assumptions.Select(a => "• " + a)) + "\n");
            }
            if (b.Plan != "") t.Append("\n# Thiết kế dự án\n" + b.Plan);
            return t.ToString();
        }
        t.Append($"# {(b.Stage == CompanyStage.DesignApproval ? "🎨 Giao diện đã xong" : "📦 Sản phẩm đã xong")}{(b.Brief?.Name is { Length: > 0 } name ? ": " + name : "")}\n{b.Result}\n");
        if (b.Stage != CompanyStage.ClientReview) return t.ToString();
        if (b.Brief is { Requirements.Count: > 0 } done)
            t.Append("\n# Yêu cầu\n" + string.Join("\n", done.Requirements.Select(r => $"{(r.Met switch { true => "✅", false => "❌", _ => "▫️" })} {r.Id}. {r.Title}" + (r.Met == false && r.Note != "" ? ": " + r.Note : ""))) + "\n");
        if (b.Tests.Count > 0)
            t.Append($"\nKiểm thử đạt **{b.Tests.Count(x => x.Ok)}/{b.Tests.Count}** ca." + string.Concat(b.Tests.Where(x => !x.Ok).Select(x => $"\n❌ {x.Title}")));
        return t.ToString();
    }

    public static (string Question, string Yes) Ask(CompanyStage stage) => stage switch
    {
        CompanyStage.DesignApproval => ("Duyệt giao diện để công ty bắt đầu lập trình? Muốn đổi gì thì nhắn góp ý vào đây.", "✅ Duyệt giao diện"),
        CompanyStage.ClientReview => ("Nghiệm thu sản phẩm? Muốn dùng thử thì mở trên máy tính; muốn sửa gì thì nhắn góp ý vào đây.", "✅ Nghiệm thu"),
        _ => ("Đồng ý với hồ sơ này để công ty bắt đầu làm? Chưa đúng ý thì nhắn góp ý vào đây.", "✅ Đồng ý, bắt đầu làm")
    };
}
