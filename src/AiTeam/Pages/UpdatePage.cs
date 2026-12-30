using AiTeam.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AiTeam;

/// <summary>App tự cập nhật: kiểm tra GitHub Releases, tải sẵn bản mới, và thay file khi đóng app.</summary>
public partial class MainWindow
{
    const string Repository = "zenix-vn/AI-Team-Agent";
    readonly Updater _updater = new(Repository);
    readonly CancellationTokenSource _closing = new();
    AppUpdate? _update;
    bool _staged, _checkingUpdate, _restart;
    string _updateText = "";

    static string? Exe => Environment.ProcessPath;
    /// <summary>Bản dựng khi lập trình thì không tự thay.</summary>
    static bool CanUpdate => Exe is { } exe && Path.GetFileName(exe).Equals("AITeam.exe", StringComparison.OrdinalIgnoreCase) && !exe.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase);

    void SetupUpdates()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        timer.Tick += (_, _) => { if (_s.AutoUpdate) _ = CheckUpdateAsync(false); };
        Loaded += (_, _) =>
        {
            if (!CanUpdate) return;
            if (!Others()) Updater.CleanUp(Exe!);
            timer.Start();
            if (_s.AutoUpdate) _ = CheckUpdateAsync(false);
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            _closing.Cancel();
            _updater.Dispose();
            if (!_staged || !(_restart || _s.AutoUpdate)) return;
            // Cửa sổ khác còn chạy từ file này thì để lần sau, vì đổi file lúc đó có thể làm nó lỗi.
            if (Others()) return;
            var swapped = Updater.Swap(Exe!);
            if (_restart) Process.Start(new ProcessStartInfo(Exe!) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe!)! });
            else if (!swapped) return;
        };
    }

    static bool Others()
    {
        var me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe!)))
            using (p)
                try { if (p.Id != me && string.Equals(p.MainModule?.FileName, Exe, StringComparison.OrdinalIgnoreCase)) return true; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* tiến trình vừa đóng hoặc của người khác */ }
        return false;
    }

    /// <param name="asked">Người dùng bấm kiểm tra: báo cả khi không có gì mới hoặc lỗi mạng.</param>
    async Task CheckUpdateAsync(bool asked)
    {
        if (_checkingUpdate || _staged) return;
        _checkingUpdate = true;
        void Say(string text) { _updateText = text; ShowUpdate(); }
        try
        {
            if (asked) Say("Đang kiểm tra…");
            var found = await Task.Run(() => _updater.CheckAsync(typeof(MainWindow).Assembly.GetName().Version!, _closing.Token));
            if (found == null) { Say(asked ? "Bạn đang dùng bản mới nhất." : ""); return; }
            _update = found;
            if (!CanUpdate) { Say($"Đã có bản {found.Version} trên GitHub."); return; }
            Say($"Đang tải bản {found.Version} ({found.Size / 1048576d:N0} MB)…");
            await Task.Run(async () =>
            {
                var fresh = await _updater.DownloadAsync(found, Path.Combine(Settings.Dir, "cap-nhat"), _closing.Token);
                await Updater.StageAsync(Exe!, fresh, found.Sha256);
            });
            _staged = true;
            Say($"Bản {found.Version} đã sẵn sàng, sẽ dùng từ lần mở app sau.");
        }
        catch (Exception) when (_closing.IsCancellationRequested) { }
        catch (Exception e) { Say(asked || _update != null ? "Chưa cập nhật được: " + e.Message : ""); }
        finally { _checkingUpdate = false; ShowUpdate(); }
    }

    void ShowUpdate()
    {
        if (IsLoaded && SettingsHost.IsVisible && _category == AboutCategory) _preferences.Content = Ui.Scroll(AboutTeam());
    }

    void RestartToUpdate()
    {
        if (_cts != null || !Idle) { MessageBox.Show(this, "Công ty đang làm việc. Hãy đợi xong hoặc bấm Dừng rồi cập nhật.", "Cập nhật AI Team"); return; }
        if (Others()) { MessageBox.Show(this, "Còn một cửa sổ AI Team khác đang mở. Hãy đóng nó rồi thử lại.", "Cập nhật AI Team"); return; }
        _restart = true;
        Close();
    }

    FrameworkElement UpdateCard()
    {
        var auto = new CheckBox { IsChecked = _s.AutoUpdate, VerticalAlignment = VerticalAlignment.Center, Style = (Style)SettingsHost.Resources["ParticipationSwitch"] };
        auto.Click += (_, _) => { _s.AutoUpdate = auto.IsChecked == true; Guard(SaveSettings); };
        var action = _staged ? Ui.Primary("Khởi động lại để cập nhật", RestartToUpdate) : Ui.Button("Kiểm tra bản mới", () => _ = CheckUpdateAsync(true));
        action.IsEnabled = !_checkingUpdate || _staged;
        return Ui.Stack(12, Setting("Tự cập nhật", "App tự tải bản mới từ GitHub và dùng từ lần mở sau. Dự án, cài đặt và sổ tay công ty giữ nguyên.", auto),
            Ui.Card(Ui.Split(Ui.Text(_updateText == "" ? "Bản mới được phát hành trên GitHub." : _updateText), action)));
    }
}
