using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace AiTeam.Core;

public enum DesignKind { Image, Logo, Mockup }

public record Design(DesignKind Kind, string Brief, string Ratio, string Style, string Folder)
{
    public string DirectoryIn(string root)
    {
        var path = Path.GetFullPath(root);
        if (Path.IsPathRooted(Folder)) throw new IOException("Hãy nhập đường dẫn tương đối.");
        foreach (var part in Folder.Replace('\\', '/').Split('/'))
        {
            if (string.IsNullOrWhiteSpace(part) || part.Trim() != part || part.EndsWith('.') ||
                part.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':') ||
                Regex.IsMatch(part, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase))
                throw new IOException("Thư mục dự án không hợp lệ.");
            path = Path.Combine(path, part);
            if (new DirectoryInfo(path).LinkTarget != null || File.Exists(path) ||
                Directory.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Không lưu qua liên kết hoặc file.");
        }
        return path;
    }

    public string Prompt()
    {
        var format = Kind switch
        {
            DesignKind.Image => "Dùng công cụ tạo ảnh thật (image_generation), sao chép PNG/JPG từ nơi công cụ lưu vào thư mục đích. Nếu thiếu công cụ, dừng và báo rõ lý do, không vẽ bằng code.",
            DesignKind.Logo => "Viết logo/icon SVG độc lập, không script.",
            _ => "Viết mockup HTML với CSS nội tuyến, không script."
        };
        return $"""
            {format}
            Chỉ tạo file thật mới trong "{Folder.Replace('\\', '/')}" tương đối với thư mục làm việc. Tạo thư mục nếu cần.
            Không ghi đè, sửa hay xóa file cũ. Không theo liên kết. Báo đường dẫn file và nguồn ảnh nếu có.
            Tỉ lệ {Ratio}. Phong cách: {Style}
            Mô tả: {Brief}
            """;
    }

    public IEnumerable<string> Files(string root)
    {
        var dir = DirectoryIn(root);
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
            if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                file.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".svg" or ".html")
                yield return file.FullName;
    }

    public bool Valid(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (Kind == DesignKind.Image)
            {
                Span<byte> bytes = stackalloc byte[8];
                stream.ReadExactly(bytes);
                return ext == ".png" ? bytes.SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) :
                    ext is ".jpg" or ".jpeg" && bytes.StartsWith(new byte[] {255,216,255});
            }
            if (stream.Length > 8_000_000) return false;
            if (Kind == DesignKind.Logo && ext == ".svg")
            {
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
                return XDocument.Load(reader).Root?.Name.LocalName == "svg";
            }
            return ext == ".html" && Kind == DesignKind.Mockup &&
                Regex.IsMatch(new StreamReader(stream).ReadToEnd(), @"<html\b[^>]*>.*<body\b[^>]*>.*</body\s*>.*</html\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking);
        }
        catch (Exception e) when (e is IOException or XmlException or UnauthorizedAccessException) { return false; }
    }
}
