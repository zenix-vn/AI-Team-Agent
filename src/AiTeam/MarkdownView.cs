using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace AiTeam;

public partial class MainWindow
{
    // Deliberately small Markdown subset; unmatched markup remains plain text.
    static void AddMarkdown(Section section, string text)
    {
        bool code = false;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("```")) { code = !code; continue; }
            var line = raw;
            if (!code && line.StartsWith('|'))
            {
                if (line.All(c => c is '|' or '-' or ':' or ' ')) continue;
                line = "- " + string.Join(" · ", line.Trim(' ', '|').Split('|', StringSplitOptions.TrimEntries));
            }
            var p = new Paragraph { Margin = new(0, 0, 0, 3) };
            if (code) { p.FontFamily = new FontFamily("Consolas"); p.Inlines.Add(new Run(line)); }
            else
            {
                int level = 0;
                while (level < line.Length && level < 6 && line[level] == '#') level++;
                if (level > 0 && level < line.Length && line[level] == ' ')
                { p.FontSize = Math.Max(14, 20 - level); p.FontWeight = FontWeights.SemiBold; line = line[(level + 1)..]; }
                else if (line.StartsWith("- ") || line.StartsWith("* ")) line = "• " + line[2..];
                AddInline(p, line);
            }
            section.Blocks.Add(p);
        }
    }

    static void AddInline(Paragraph p, string line)
    {
        var pattern = @"\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\((https?://[^\s)]+)\)";
        int pos = 0;
        foreach (Match m in Regex.Matches(line, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)))
        {
            p.Inlines.Add(new Run(line[pos..m.Index]));
            if (m.Groups[1].Success) p.Inlines.Add(new Bold(new Run(m.Groups[1].Value)));
            else if (m.Groups[2].Success) p.Inlines.Add(new Run(m.Groups[2].Value) { FontFamily = new FontFamily("Consolas") });
            else if (Uri.TryCreate(m.Groups[4].Value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                var link = new Hyperlink(new Run(m.Groups[3].Value));
                link.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception) { } };
                p.Inlines.Add(link);
            }
            else p.Inlines.Add(new Run(m.Value));
            pos = m.Index + m.Length;
        }
        p.Inlines.Add(new Run(line[pos..]));
    }
}
