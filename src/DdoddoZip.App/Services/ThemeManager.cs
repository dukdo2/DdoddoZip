using System.Windows;
using Microsoft.Win32;

namespace DdoddoZip.App.Services;

/// <summary>F17 theme. Swaps the color palette dictionary (Palette.Light/Dark.xaml) at runtime so
/// every DynamicResource color in Theme.xaml updates live. "System" follows the Windows apps theme.
/// Named AppTheme to avoid the .NET 10 WPF System.Windows.ThemeMode type.</summary>
public enum AppTheme { System, Light, Dark }

public static class ThemeManager
{
    public static AppTheme FromSetting(string? s) => s switch
    {
        "light" => AppTheme.Light,
        "dark" => AppTheme.Dark,
        _ => AppTheme.System,
    };

    public static string ToSetting(AppTheme m) => m switch
    {
        AppTheme.Light => "light",
        AppTheme.Dark => "dark",
        _ => "system",
    };

    /// <summary>Loads the matching palette and replaces the palette dictionary (index 0 per App.xaml).</summary>
    public static void Apply(AppTheme mode)
    {
        bool dark = mode == AppTheme.Dark || (mode == AppTheme.System && SystemUsesDark());
        var uri = new Uri(dark
            ? "pack://application:,,,/Palette.Dark.xaml"
            : "pack://application:,,,/Palette.Light.xaml");
        var palette = new ResourceDictionary { Source = uri };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = palette;
        else merged.Insert(0, palette);
    }

    public static void ApplyFromSettings() => Apply(FromSetting(AppSettings.Current.Theme));

    /// <summary>True when Windows is set to a dark apps theme.</summary>
    private static bool SystemUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int i && i == 0;
        }
        catch { return false; }
    }
}
