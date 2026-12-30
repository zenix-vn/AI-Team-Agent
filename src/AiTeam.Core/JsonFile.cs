using System.Text.Json;

namespace AiTeam.Core;

// Kho nhỏ dùng chung trong một tiến trình. Khoá bao trọn chu kỳ đọc, sửa và thay file.
internal sealed class JsonFile<T>(string file, Func<List<T>, bool>? validate = null, bool skipCorrupt = false)
{
    static readonly Lock Gate = new();
    internal static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, WriteIndented = true
    };
    readonly string _file = Path.GetFullPath(file);

    internal List<T> Read()
    {
        lock (Gate)
        {
            byte[] data;
            try { data = File.ReadAllBytes(_file); }
            catch (FileNotFoundException) { return []; }
            catch (DirectoryNotFoundException) { return []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Không đọc được tệp {_file}.", e);
            }
            try
            {
                var items = JsonSerializer.Deserialize<List<T>>(data, Options);
                if (items == null || items.Contains(default!) || validate?.Invoke(items) == false)
                    throw new JsonException();
                return items;
            }
            catch (Exception e) when (e is JsonException or ArgumentException or NotSupportedException)
            {
                Write(_file + ".bak", data);
                if (skipCorrupt) return [];
                throw new InvalidDataException($"Dữ liệu bị hỏng. Đã giữ bản sao tại {_file}.bak. Hãy sửa tệp trước khi ghi tiếp.", e);
            }
        }
    }

    internal void Update(Action<List<T>> change)
    {
        lock (Gate)
        {
            var items = Read();
            change(items);
            if (validate?.Invoke(items) == false) throw new ArgumentException("Bản ghi không hợp lệ.");
            Write(_file, JsonSerializer.SerializeToUtf8Bytes(items, Options));
        }
    }

    static void Write(string file, byte[] data)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Không ghi được tệp {file}.", e);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

internal static class ProjectPaths
{
    internal static string Full(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Chưa nhập đường dẫn dự án.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static bool Same(string a, string b) =>
        string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);
}
