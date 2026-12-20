using System.Diagnostics;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using DdoddoZip.App.Services;
using DdoddoZip.Core;

namespace DdoddoZip.App.Views;

/// <summary>S5: progress, speed, time left, cancel. Report() may be called from any thread.</summary>
public partial class ProgressWindow : Window, IProgress<ArchiveProgress>
{
    private readonly string _title;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _lock = new();
    private ArchiveProgress _latest;
    private bool _hasNew;
    private bool _closingByCode;
    private bool _cancelRequested;

    // speed and time left come from a sliding average of recent samples
    private readonly EtaEstimator _eta = new(windowSeconds: 5);

    public event Action? CancelRequested;

    public ProgressWindow(string title)
    {
        InitializeComponent();
        _title = title;
        Title = title;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Refresh(), Dispatcher);
        _timer.Start();
        Closing += (_, e) =>
        {
            if (_closingByCode) return;
            e.Cancel = true;
            AskCancel();
        };
    }

    public void Report(ArchiveProgress value)
    {
        lock (_lock)
        {
            _latest = value;
            _hasNew = true;
        }
    }

    private void Refresh()
    {
        ArchiveProgress p;
        lock (_lock)
        {
            if (!_hasNew) return;
            p = _latest;
            _hasNew = false;
        }

        var percent = p.Fraction * 100;
        Title = $"{_title} ({percent:N0}%)";
        Bar.Value = p.Fraction * 1000;
        Taskbar.ProgressValue = p.Fraction;
        if (!string.IsNullOrEmpty(p.CurrentItem))
            CurrentItem.Text = Path.GetFileName(p.CurrentItem);
        SizeText.Text = p.TotalBytes > 0 ? $"{Fmt.Bytes(p.CompletedBytes)} / {Fmt.Bytes(p.TotalBytes)}" : "";

        var left = _eta.Update(_clock.Elapsed.TotalSeconds, p.CompletedBytes, p.TotalBytes);
        if (_eta.BytesPerSecond is { } speed)
            SpeedText.Text = LocalizationManager.S("Prog_Speed", Fmt.Bytes((ulong)speed));

        // "37% · about 1m 20s left"; nothing is promised before there is a speed to base it on.
        var percentText = $"{percent:N0}%";
        if (p.TotalBytes > 0 && left is { } remaining && remaining > TimeSpan.Zero)
            percentText += " · " + LocalizationManager.S("Prog_EtaLeft", Fmt.Duration(remaining));
        else if (p.TotalBytes > 0 && left is null && p.CompletedBytes < p.TotalBytes)
            percentText += " · " + LocalizationManager.S("Prog_EtaCalculating");
        PercentText.Text = percentText;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => AskCancel();

    private void AskCancel()
    {
        if (_cancelRequested) return;
        var answer = MessageBox.Show(this, LocalizationManager.S("Prog_CancelAsk"), LocalizationManager.S("Common_Brand"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        _cancelRequested = true;
        CancelButton.IsEnabled = false;
        CancelButton.Content = LocalizationManager.S("Prog_Cancelling");
        Taskbar.ProgressState = TaskbarItemProgressState.Paused;
        CancelRequested?.Invoke();
    }

    public void CloseQuietly()
    {
        if (_closingByCode) return;
        _closingByCode = true;
        _timer.Stop();
        Close();
    }
}
