using System.Windows;
using DdoddoZip.App.Services;

namespace DdoddoZip.App.Views;

/// <summary>S6: asks for an archive password.</summary>
public partial class PasswordWindow : Window
{
    private bool _syncing;

    private PasswordWindow()
    {
        InitializeComponent();
    }

    // What the last question was, so a retry for the same file picks up where the person left off.
    private static string? _lastArchive;
    private static string? _lastTried;
    private static int _attempt;
    private static Point? _lastPosition;

    public static string? Ask(Window? owner, string archivePath, bool previousWasWrong)
    {
        // A wrong answer for the same file is a retry; anything else starts over.
        bool retry = previousWasWrong && string.Equals(_lastArchive, archivePath, StringComparison.OrdinalIgnoreCase);
        _attempt = retry ? _attempt + 1 : 1;
        _lastArchive = archivePath;

        var w = new PasswordWindow();
        if (owner is { IsVisible: true }) w.Owner = owner;
        else { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.ShowInTaskbar = true; }
        w.FileName.Text = Path.GetFileName(archivePath);

        if (previousWasWrong)
        {
            // Show the error inside the same kind of window, in the same place, with the old
            // text selected: the next keystroke replaces it, a small typo can be fixed in place.
            w.WrongText.Text = LocalizationManager.S("Pwd_WrongAttempt", Math.Max(2, _attempt));
            w.WrongText.Visibility = Visibility.Visible;
            if (retry && _lastPosition is { } pos)
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = pos.X;
                w.Top = pos.Y;
            }
            if (retry && !string.IsNullOrEmpty(_lastTried)) w.Hidden.Password = _lastTried;
        }
        else
        {
            _lastTried = null;
            _lastPosition = null;
        }

        w.Loaded += (_, _) => { w.Hidden.Focus(); w.Hidden.SelectAll(); };
        bool ok = w.ShowDialog() == true;
        _lastPosition = w._closedAt;
        if (!ok) { _lastTried = null; return null; }
        _lastTried = w.Hidden.Password;
        return _lastTried;
    }

    private Point _closedAt;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closedAt = new Point(Left, Top);
        base.OnClosing(e);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Hidden.Password.Length == 0)
        {
            Hidden.Focus();
            return;
        }
        // Typing the same wrong text again is cheap to catch: say so without asking the engine.
        if (WrongText.Visibility == Visibility.Visible && Hidden.Password == _lastTried)
        {
            Hidden.Focus();
            Hidden.SelectAll();
            return;
        }
        DialogResult = true;
    }

    private void Show_Changed(object sender, RoutedEventArgs e)
    {
        bool show = ShowToggle.IsChecked == true;
        Visible.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Hidden.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) Visible.Focus(); else Hidden.Focus();
    }

    private void Hidden_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        Visible.Text = Hidden.Password;
        _syncing = false;
    }

    private void Visible_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        Hidden.Password = Visible.Text;
        _syncing = false;
    }
}
