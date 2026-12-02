using System.Runtime.InteropServices;
using System.Windows;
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
        ShareStatus.Text = LocalizationManager.S(ok ? "About_ShareCopied" : "About_ShareFailed");
        ShareStatus.Visibility = Visibility.Visible;

        _shareTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _shareTimer.Stop();
        _shareTimer.Tick -= HideShareStatus;
        _shareTimer.Tick += HideShareStatus;
        _shareTimer.Start();
    }

    private void HideShareStatus(object? sender, EventArgs e)
    {
        _shareTimer?.Stop();
        ShareStatus.Visibility = Visibility.Collapsed;
    }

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
