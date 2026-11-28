using System.Windows;
using Microsoft.Win32;

namespace DdoddoZip.App.Services;

/// <summary>F17 theme. Swaps the color palette dictionary (Palette.Light/Dark.xaml) at runtime so
/// every DynamicResource color in Theme.xaml updates live. "System" follows the Windows apps theme.</summary>
public enum ThemeMode { System, Light, Dark }

public static class ThemeManager
{
    public static ThemeMode FromSetting(string? s) => s switch
    {
        "light" => ThemeMode.Light,
        "dark" => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    public static string ToSetting(ThemeMode m) => m switch
    {
        ThemeMode.Light => "light",
        ThemeMode.Dark => "dark",
        _ => "system",
    };

    /// <summary>Loads the matching palette and replaces the palette dictionary (index 0 per App.xaml).</summary>
    public static void Apply(ThemeMode mode)
    {
        bool dark = mode == ThemeMode.Dark || (mode == ThemeMode.System && SystemUsesDark());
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
