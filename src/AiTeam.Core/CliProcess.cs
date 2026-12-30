using System.Diagnostics;
using System.Text;

namespace AiTeam.Core;

internal static class CliProcess
{
    static readonly UTF8Encoding Utf8 = new(false);

    internal static async Task<(int Code, string Out, string Err)> RunAsync(string program, string dir,
        IEnumerable<string> args, string? stdin, CancellationToken ct, TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = timeout.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
        if (timeout.HasValue) deadline!.CancelAfter(timeout.Value);
        var token = deadline?.Token ?? ct;
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        if (environment != null)
            foreach (var (key, value) in environment) psi.Environment[key] = value;

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Không chạy được {program}.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            try
            {
                if (stdin != null) await process.StandardInput.WriteAsync(stdin.AsMemory(), token);
                await process.StandardInput.DisposeAsync();
            }
            catch (IOException) { /* Lệnh có thể thoát trước khi đọc stdin. Đọc mã thoát và stderr. */ }
            await process.WaitForExitAsync(token);
            return (process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* Tiến trình vừa thoát. */ }
            catch (System.ComponentModel.Win32Exception) { /* Không còn quyền kết thúc tiến trình. */ }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"Đã quá thời gian chờ lệnh {program}.");
        }
    }
}
