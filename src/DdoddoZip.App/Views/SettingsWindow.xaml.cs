using System.Windows;
using DdoddoZip.App.Services;

namespace DdoddoZip.App.Views;

/// <summary>Settings dialog (1.2). Theme now; language is added with the localization work.</summary>
public partial class SettingsWindow : Window
{
    private bool _ready;

    public SettingsWindow()
    {
        InitializeComponent();
        var mode = ThemeManager.FromSetting(AppSettings.Current.Theme);
        (mode switch
        {
            AppTheme.Light => ThemeLight,
            AppTheme.Dark => ThemeDark,
            _ => ThemeSystem,
        }).IsChecked = true;
        _ready = true;
    }

    public static void Show(Window? owner)
    {
        var w = new SettingsWindow { Owner = owner };
        w.ShowDialog();
    }

    private void Theme_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var mode = ThemeLight.IsChecked == true ? AppTheme.Light
                 : ThemeDark.IsChecked == true ? AppTheme.Dark
                 : AppTheme.System;
        AppSettings.Current.Theme = ThemeManager.ToSetting(mode);
        AppSettings.Current.Save();
        ThemeManager.Apply(mode);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
