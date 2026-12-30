using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace AiTeam;

/// <summary>Bảng màu sáng và tối. Mọi màu trong app lấy từ đây qua DynamicResource.</summary>
static class Theme
{
    static readonly (string Key, string Light, string Dark)[] Palette =
    [
        ("BackgroundBrush", "#F5F6F8", "#15171C"), ("SurfaceBrush", "#FFFFFF", "#1D2027"), ("RaisedBrush", "#ECEFF4", "#282C36"),
        ("BorderBrush", "#D5DBE4", "#343946"), ("TextBrush", "#1A2130", "#E9EBF0"), ("MutedBrush", "#56627A", "#A3ABBA"),
        ("AccentBrush", "#2B5FD9", "#7AA5FF"), ("OnAccentBrush", "#FFFFFF", "#0D1526"),
        ("DangerBrush", "#B3261E", "#FF9A94"), ("ReadyBrush", "#0B6B4B", "#6FD6AE"), ("WarningBrush", "#8A5300", "#F5C26B"),
        ("AddedBackground", "#E2F5EA", "#16352A"), ("RemovedBackground", "#FCE6E5", "#43272A"),
        ("AgentClaude", "#A2441C", "#F2A583"), ("AgentCodex", "#0B6B4B", "#6FD6AE"), ("AgentGemini", "#2F57AD", "#A3C0FF")
    ];

    public static bool SystemIsLight => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int and not 0;

    public static void Apply(string name)
    {
        var light = name == "Light" || name != "Dark" && SystemIsLight;
        Application.Current.ThemeMode = light ? ThemeMode.Light : ThemeMode.Dark;
        foreach (var (key, l, d) in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? l : d));
            brush.Freeze();
            Application.Current.Resources[key] = brush;
        }
    }
}
