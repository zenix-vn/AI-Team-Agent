using System.Windows;

namespace AiTeam;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, a) =>
        {
            MessageBox.Show(a.Exception.Message, "AI Team - lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = true;
        };
        base.OnStartup(e);
    }
}
