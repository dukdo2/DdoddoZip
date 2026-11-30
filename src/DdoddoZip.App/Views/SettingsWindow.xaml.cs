using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DdoddoZip.App.Services;

namespace DdoddoZip.App.Views;

/// <summary>Settings dialog (1.2): language (F21), theme (F17) and the Explorer menu toggle.</summary>
public partial class SettingsWindow : Window
{
    private bool _ready;

    public SettingsWindow()
    {
        InitializeComponent();

        // Language: select the item whose Tag matches the saved value ("auto" by default).
        string lang = AppSettings.Current.Language is { Length: > 0 } s ? s : "auto";
        foreach (ComboBoxItem item in LangBox.Items)
        {
            if ((string)item.Tag == lang) { item.IsSelected = true; break; }
        }
        if (LangBox.SelectedItem is null) LangBox.SelectedIndex = 0; // fall back to "auto"

        // Theme radio.
        var mode = ThemeManager.FromSetting(AppSettings.Current.Theme);
        (mode switch
        {
            AppTheme.Light => ThemeLight,
            AppTheme.Dark => ThemeDark,
            _ => ThemeSystem,
        }).IsChecked = true;

        // Explorer right-click menu: reflect whether it is registered for all users (HKLM).
        ContextMenuBox.IsChecked = ShellIntegration.IsRegistered(machine: true);

        _ready = true;
    }

    public static void Show(Window? owner)
    {
        var w = new SettingsWindow { Owner = owner };
        w.ShowDialog();
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (LangBox.SelectedItem is not ComboBoxItem item) return;
        string lang = (string)item.Tag;
        AppSettings.Current.Language = lang;
        AppSettings.Current.Save();
        LocalizationManager.Instance.SetCulture(LocalizationManager.Resolve(lang));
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

    /// <summary>
    /// Turns the Explorer right-click menu on or off for all users. The menu lives in HKLM, so this
    /// re-launches the app elevated with the register/unregister switch (one admin prompt). Declining
    /// the prompt or any failure leaves the box showing the real state, and never crashes the app.
    /// </summary>
    private async void ContextMenu_Click(object sender, RoutedEventArgs e)
    {
        bool enable = ContextMenuBox.IsChecked == true;
        ContextMenuBox.IsEnabled = false;
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, enable ? "--register-shell" : "--unregister-shell")
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            if (Process.Start(psi) is { } p)
                await Task.Run(p.WaitForExit);
        }
        catch (Win32Exception)
        {
            // UAC declined (1223) or the helper could not start: fall through and re-sync below.
        }

        _ready = false;
        ContextMenuBox.IsChecked = ShellIntegration.IsRegistered(machine: true);
        _ready = true;
        ContextMenuBox.IsEnabled = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
