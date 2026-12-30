using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AiTeam.Core;

public record TelegramButton(string Text, string Data);

/// <summary>Một tin nhắn hoặc một lần bấm nút. CallbackId khác null là bấm nút, khi đó Text là dữ liệu của nút.</summary>
public record TelegramUpdate(long Id, long ChatId, long UserId, bool Private, string Name, string Text, DateTimeOffset? At, string? CallbackId, int MessageId);

/// <summary>Code là mã lỗi Telegram trả về, 0 nếu không liên lạc được. Không bao giờ chứa token.</summary>
public class TelegramException(int code, string message, int retryAfter = 0) : Exception(message)
{
    public int Code => code;
    public int RetryAfter => retryAfter;
}

/// <summary>Gọi Telegram Bot API. Địa chỉ gọi có token nên không đưa địa chỉ vào lỗi hay nhật ký.</summary>
public sealed class TelegramApi(string token, HttpMessageHandler? handler = null, string server = "https://api.telegram.org") : IDisposable
{
    readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(100) };

    /// <summary>Token do BotFather cấp có dạng 123456789:AA…</summary>
    public static bool LooksValid(string token) => System.Text.RegularExpressions.Regex.IsMatch(token, @"^\d{5,}:[A-Za-z0-9_-]{30,}$");

    async Task<JsonElement> CallAsync(string method, HttpContent? content, CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsync($"{server.TrimEnd('/')}/bot{token}/{method}", content, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.GetProperty("ok").GetBoolean()) return root.GetProperty("result").Clone();
            var wait = root.TryGetProperty("parameters", out var p) && p.TryGetProperty("retry_after", out var r) ? r.GetInt32() : 0;
            throw new TelegramException(root.TryGetProperty("error_code", out var c) ? c.GetInt32() : (int)response.StatusCode,
                root.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "", wait);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new TelegramException(0, "Không liên lạc được với Telegram.");
        }
    }

    Task<JsonElement> PostAsync(string method, object body, CancellationToken ct) => CallAsync(method, JsonContent.Create(body), ct);

    /// <summary>Tên người dùng của bot, không có @.</summary>
    public async Task<string> NameAsync(CancellationToken ct) => (await CallAsync("getMe", null, ct)).GetProperty("username").GetString()!;

    public Task CommandsAsync(IEnumerable<(string Name, string Text)> commands, CancellationToken ct) =>
        PostAsync("setMyCommands", new { commands = commands.Select(c => new { command = c.Name, description = c.Text }) }, ct);

    public async Task<List<TelegramUpdate>> UpdatesAsync(long offset, int seconds, CancellationToken ct)
    {
        var list = new List<TelegramUpdate>();
        foreach (var u in (await PostAsync("getUpdates", new { offset, timeout = seconds, allowed_updates = new[] { "message", "callback_query" } }, ct)).EnumerateArray())
        {
            var id = u.GetProperty("update_id").GetInt64();
            var press = u.TryGetProperty("callback_query", out var q);
            var from = press ? q : u.TryGetProperty("message", out var m) ? m : default;
            // Nút trên tin quá cũ có thể không kèm tin nhắn; vẫn phải ghi nhận Id để không nhận lại mãi.
            var message = press ? q.TryGetProperty("message", out var qm) ? qm : default : from;
            if (from.ValueKind != JsonValueKind.Object || message.ValueKind != JsonValueKind.Object || !from.TryGetProperty("from", out var user))
            {
                list.Add(new(id, 0, 0, false, "", "", null, null, 0));
                continue;
            }
            var chat = message.GetProperty("chat");
            string Get(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var sent = message.TryGetProperty("date", out var date) && date.GetInt64() is > 0 and var s && !press ? DateTimeOffset.FromUnixTimeSeconds(s) : (DateTimeOffset?)null;
            list.Add(new(id, chat.GetProperty("id").GetInt64(), user.GetProperty("id").GetInt64(), Get(chat, "type") == "private",
                (Get(user, "first_name") + " " + Get(user, "last_name")).Trim(), press ? Get(q, "data") : Get(message, "text"), sent,
                press ? Get(q, "id") : null, message.TryGetProperty("message_id", out var mid) ? mid.GetInt32() : 0));
        }
        return list;
    }

    static object? Keyboard(IReadOnlyList<TelegramButton[]>? rows) => rows is not { Count: > 0 } ? null
        : new { inline_keyboard = rows.Select(r => r.Select(b => new { text = b.Text, callback_data = b.Data })) };

    /// <summary>markup: text là HTML theo quy định của Telegram.</summary>
    public Task SendAsync(long chat, string text, bool markup, bool silent, IReadOnlyList<TelegramButton[]>? buttons, CancellationToken ct)
    {
        var body = new Dictionary<string, object> { ["chat_id"] = chat, ["text"] = text, ["disable_notification"] = silent, ["link_preview_options"] = new { is_disabled = true } };
        if (markup) body["parse_mode"] = "HTML";
        if (Keyboard(buttons) is { } keys) body["reply_markup"] = keys;
        return PostAsync("sendMessage", body, ct);
    }

    /// <summary>Gửi ảnh. Ảnh quá dài hoặc quá nặng thì Telegram không nhận dạng ảnh, khi đó gửi dạng tệp.</summary>
    public async Task SendPictureAsync(long chat, string file, string caption, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync(file, ct);
        async Task Send(string method, string field)
        {
            using var form = new MultipartFormDataContent { { new StringContent(chat.ToString()), "chat_id" }, { new StringContent(caption), "caption" }, { new StringContent("true"), "disable_notification" } };
            var part = new ByteArrayContent(data);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, field, Path.GetFileName(file));
            await CallAsync(method, form, ct);
        }
        if (data.Length < 9_000_000)
            try { await Send("sendPhoto", "photo"); return; }
            catch (TelegramException e) when (e.Code is 400 or 413) { }
        await Send("sendDocument", "document");
    }

    public Task AnswerAsync(string callback, string text, CancellationToken ct) => PostAsync("answerCallbackQuery", new { callback_query_id = callback, text }, ct);

    /// <summary>Gỡ các nút của một tin đã được xử lý.</summary>
    public Task ClearButtonsAsync(long chat, int message, CancellationToken ct) => PostAsync("editMessageReplyMarkup", new { chat_id = chat, message_id = message }, ct);

    public void Dispose() => _http.Dispose();
}
