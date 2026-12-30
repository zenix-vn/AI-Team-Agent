using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace AiTeam.Core;

public record AppUpdate(Version Version, string Url, string Sha256, long Size, string Page);

/// <summary>
/// Tự cập nhật từ GitHub Releases của chính app. Chỉ gửi đi một yêu cầu đọc, không kèm thông tin gì của người dùng.
/// Tải về rồi đối chiếu SHA-256 mà GitHub công bố; file đang chạy chỉ bị thay khi app đóng.
/// </summary>
public sealed class Updater(string repo, HttpMessageHandler? handler = null) : IDisposable
{
    const string Asset = "AITeam.exe";
    const long MaxSize = 400_000_000;
    readonly HttpClient _http = new(handler ?? new SocketsHttpHandler()) { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>Bản phát hành mới hơn bản đang chạy, hoặc null.</summary>
    public async Task<AppUpdate?> CheckAsync(Version current, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var ask = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        ask.Headers.UserAgent.Add(new ProductInfoHeaderValue("AITeam", "1"));
        ask.Headers.Accept.Add(new("application/vnd.github+json"));
        using var answer = await _http.SendAsync(ask, limit.Token);
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        answer.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(limit.Token));
        return Read(doc.RootElement, repo, current);
    }

    public static AppUpdate? Read(JsonElement r, string repo, Version current)
    {
        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        if (!Version.TryParse(Text(r, "tag_name").TrimStart('v'), out var version) || Three(version) <= Three(current)) return null;
        if (!r.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var a in assets.EnumerateArray())
        {
            var (url, digest) = (Text(a, "browser_download_url"), Text(a, "digest"));
            if (Text(a, "name") != Asset || !url.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!digest.StartsWith("sha256:") || digest.Length != 71 || !a.TryGetProperty("size", out var s) || !s.TryGetInt64(out var size) || size is <= 0 or > MaxSize) continue;
            return new(Three(version), url, digest[7..].ToLowerInvariant(), size, $"https://github.com/{repo}/releases");
        }
        return null;
    }

    static Version Three(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>Tải vào folder và kiểm tra. Đã tải đúng từ trước thì dùng lại.</summary>
    public async Task<string> DownloadAsync(AppUpdate update, string folder, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"AITeam-{update.Version}.exe");
        if (File.Exists(target) && await HashAsync(target, ct) == update.Sha256) return target;
        foreach (var old in Directory.EnumerateFiles(folder, "AITeam-*")) TryDelete(old);
        var part = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tai";
        try
        {
            using (var answer = await _http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                answer.EnsureSuccessStatusCode();
                await using var from = await answer.Content.ReadAsStreamAsync(ct);
                await using var to = new FileStream(part, FileMode.CreateNew);
                var buffer = new byte[128 * 1024];
                for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
                {
                    if (to.Length + n > update.Size) throw new InvalidDataException("Bản tải về lớn hơn dung lượng đã công bố.");
                    await to.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            if (await HashAsync(part, ct) != update.Sha256) throw new InvalidDataException("Bản tải về không khớp mã SHA-256 trên GitHub nên đã bỏ.");
            File.Move(part, target, true);
            return target;
        }
        finally { TryDelete(part); }
    }

    static async Task<string> HashAsync(string file, CancellationToken ct = default)
    {
        await using var s = File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ct));
    }

    /// <summary>Chép bản mới tới cạnh file đang chạy, để lúc đóng app chỉ còn đổi tên. Báo lỗi ngay nếu không có quyền ghi.</summary>
    public static async Task StageAsync(string exe, string fresh, string sha256)
    {
        await Task.Run(() => File.Copy(fresh, exe + ".new", true));
        if (await HashAsync(exe + ".new") == sha256) return;
        TryDelete(exe + ".new");
        throw new InvalidDataException("Không chép được bản mới.");
    }

    /// <summary>Đổi chỗ bản mới với file đang chạy. Windows cho đổi tên file exe đang chạy; không đổi được thì giữ nguyên bản cũ.</summary>
    public static bool Swap(string exe)
    {
        if (!File.Exists(exe + ".new")) return false;
        try { File.Move(exe, exe + ".old", true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        try { File.Move(exe + ".new", exe); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { File.Move(exe + ".old", exe); return false; }
    }

    /// <summary>Dọn bản cũ từ lần cập nhật trước.</summary>
    public static void CleanUp(string exe) { TryDelete(exe + ".old"); TryDelete(exe + ".new"); }

    static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* còn đang dùng thì để lần sau */ }
    }

    public void Dispose() => _http.Dispose();
}
