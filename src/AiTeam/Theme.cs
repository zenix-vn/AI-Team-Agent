using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace AiTeam;

/// <summary>Bảng màu sáng và tối. Mọi màu trong app lấy từ đây qua DynamicResource.</summary>
static class Theme
{
    static readonly (string Key, string Light, string Dark)[] Palette =
    [
        ("BackgroundBrush", "#FBEFD9", "#231A32"), ("SurfaceBrush", "#FFFBF2", "#30244A"), ("RaisedBrush", "#F5E2C0", "#433463"),
        ("BorderBrush", "#D9BC8C", "#5B4886"), ("TextBrush", "#3B2A4A", "#FBF3E4"), ("MutedBrush", "#6E5877", "#C6B8DC"),
        ("AccentBrush", "#C2470F", "#FFB43A"), ("AccentEdgeBrush", "#86300A", "#C27A0E"), ("OnAccentBrush", "#FFFFFF", "#33203F"),
        ("InkBrush", "#3B2A4A", "#120B1E"),
        ("DangerBrush", "#B3261E", "#FF9A94"), ("ReadyBrush", "#23784A", "#86DE9B"), ("WarningBrush", "#8A5300", "#FFD27A"),
        ("AddedBackground", "#DDF3DF", "#1F4538"), ("RemovedBackground", "#FBE0DC", "#57293A"),
        // Tên của Windows Fluent: ô chọn, hộp chọn và danh sách dùng cùng màu với app thay vì xanh mặc định.
        ("AccentFillColorDefaultBrush", "#C2470F", "#FFB43A"), ("AccentFillColorSecondaryBrush", "#CC5F2D", "#F0A52E"), ("AccentFillColorTertiaryBrush", "#D57749", "#DB9424"),
        ("CheckBoxCheckBackgroundFillChecked", "#C2470F", "#FFB43A"), ("CheckBoxCheckBackgroundFillCheckedPointerOver", "#CC5F2D", "#F0A52E"), ("CheckBoxCheckGlyphForegroundChecked", "#FFFFFF", "#33203F"),
        ("CheckBoxCheckBackgroundStrokeChecked", "#C2470F", "#FFB43A"), ("CheckBoxCheckBackgroundStrokeCheckedPointerOver", "#CC5F2D", "#F0A52E"),
        ("RadioButtonOuterEllipseCheckedFill", "#C2470F", "#FFB43A"), ("RadioButtonOuterEllipseCheckedStroke", "#C2470F", "#FFB43A"),
        ("RadioButtonOuterEllipseCheckedFillPointerOver", "#CC5F2D", "#F0A52E"), ("RadioButtonOuterEllipseCheckedStrokePointerOver", "#CC5F2D", "#F0A52E"),
        ("ComboBoxBackground", "#FFFBF2", "#30244A"), ("ComboBoxBorderBrush", "#D9BC8C", "#5B4886"),
        ("AgentClaude", "#B04A1C", "#FFAE88"), ("AgentCodex", "#0B7A55", "#74E0B4"), ("AgentGemini", "#2F57C4", "#A3C0FF")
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
