using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DdoddoZip.App.Services;

namespace DdoddoZip.App.Views;

/// <summary>A1: version, donation and links. Updates are fully automatic (F20), so there is no
/// manual "check for updates" here.</summary>
public partial class AboutWindow : Window
{
    private const string ReportMail = "dukdo123@naver.com"; // the address the owner published in the 1.0.0 release notes

    private AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = LocalizationManager.S("About_VersionTagline", UpdateService.Current.ToString(3));

        KakaoButton.Visibility = SupportLinks.KakaoPay is null ? Visibility.Collapsed : Visibility.Visible;
        SponsorsButton.Visibility = SupportLinks.GitHubSponsors is null ? Visibility.Collapsed : Visibility.Visible;
        SupportBox.Visibility = SupportLinks.Any ? Visibility.Visible : Visibility.Collapsed;
        SupportButtons.Columns = SupportLinks.KakaoPay is not null && SupportLinks.GitHubSponsors is not null ? 2 : 1;
    }

    /// <param name="focusSupport">Opened from [♥ 후원]: put the keyboard focus on the donation buttons.</param>
    public static void Show(Window owner, bool focusSupport)
    {
        var w = new AboutWindow { Owner = owner };
        if (focusSupport)
            w.Loaded += (_, _) =>
            {
                if (SupportLinks.Any)
                    (SupportLinks.KakaoPay is not null ? w.KakaoButton : w.SponsorsButton).Focus();
            };
        w.ShowDialog();
    }

    private void Kakao_Click(object sender, RoutedEventArgs e) => OpenUrl(SupportLinks.KakaoPay);
    private void Sponsors_Click(object sender, RoutedEventArgs e) => OpenUrl(SupportLinks.GitHubSponsors);
    private void Repo_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateService.RepositoryUrl);
    private void More_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateService.AuthorPageUrl);

    private DispatcherTimer? _shareTimer;

    /// <summary>Copies the "latest release" link so the person can share it, with a short confirmation.</summary>
    private void Share_Click(object sender, RoutedEventArgs e)
    {
        bool ok = TryCopyToClipboard(UpdateService.RepositoryUrl + "/releases/latest");
        ShowShareToast(ok);
    }

    private void ShowShareToast(bool ok)
    {
        _shareTimer?.Stop();
        ShareToast.BeginAnimation(OpacityProperty, null);
        ShareToastShift.BeginAnimation(TranslateTransform.YProperty, null);

        ShareToast.Background = Brush(ok ? "#EB1F2328" : "#EB9A1B24");
        ShareToastIcon.Text = ok ? "✓" : "✕";
        ShareToastIcon.Foreground = Brush(ok ? "#4ADE80" : "#FCA5A5");
        ShareToastText.Text = LocalizationManager.S(ok ? "About_ShareCopied" : "About_ShareFailed");
        ShareToast.Visibility = Visibility.Visible;

        ShareToast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        ShareToastShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(150)));

        _shareTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.0) };
        _shareTimer.Tick -= FadeOutShareToast;
        _shareTimer.Tick += FadeOutShareToast;
        _shareTimer.Start();
    }

    private void FadeOutShareToast(object? sender, EventArgs e)
    {
        _shareTimer?.Stop();
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
        fade.Completed += (_, _) =>
        {
            // a newer toast may have started meanwhile; only collapse while the timer is idle
            if (_shareTimer is { IsEnabled: false }) ShareToast.Visibility = Visibility.Collapsed;
        };
        ShareToast.BeginAnimation(OpacityProperty, fade);
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    // The clipboard can be briefly held by another program; try a few times before giving up.
    private static bool TryCopyToClipboard(string text)
    {
        for (int i = 0; i < 3; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch (ExternalException) { System.Threading.Thread.Sleep(60); }
        }
        return false;
    }

    private void License_Click(object sender, RoutedEventArgs e)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
        OpenUrl(File.Exists(local) ? local : UpdateService.RepositoryUrl + "/blob/main/LICENSE.txt");
    }

    private void Report_Click(object sender, RoutedEventArgs e) =>
        OpenUrl($"mailto:{ReportMail}?subject={Uri.EscapeDataString(LocalizationManager.S("About_ReportSubject", UpdateService.Current.ToString(3)))}");

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OpenUrl(string? url)
    {
        if (url is null) return;
        try { ShellNative.OpenWithShell(url); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            ErrorWindow.Show(this, LocalizationManager.S("Main_CantOpen"), LocalizationManager.S("About_NoProgramForLink"), $"{url}\n{ex.Message}");
        }
    }
}
