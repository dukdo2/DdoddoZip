using System.Diagnostics;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using DdoddoZip.App.Services;
using DdoddoZip.Core;

namespace DdoddoZip.App.Views;

/// <summary>S5: progress, speed, time left, cancel. Report() may be called from any thread.</summary>
public partial class ProgressWindow : Window, IProgress<ArchiveProgress>, IProgress<BatchProgress>
{
    private BatchProgress? _batch;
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

    public void Report(BatchProgress value)
    {
        lock (_lock)
        {
            _batch = value;
            _latest = new ArchiveProgress(value.CompletedBytes, value.TotalBytes, value.Item.CurrentItem);
            _hasNew = true;
        }
    }

    private void Refresh()
    {
        ArchiveProgress p;
        BatchProgress? batch;
        lock (_lock)
        {
            if (!_hasNew) return;
            p = _latest;
            batch = _batch;
            _hasNew = false;
        }

        if (batch is { } b)
        {
            BatchText.Text = $"{b.Index} / {b.Count} · {b.ArchiveName}";
            BatchText.Visibility = Visibility.Visible;
            if (string.IsNullOrEmpty(p.CurrentItem))
                CurrentItem.Text = LocalizationManager.S("Prog_Preparing"); // not the previous archive's file
        }

        var percent = p.Fraction * 100;
        Title = $"{_title} ({percent:N0}%)";
        Bar.Value = p.Fraction * 1000;
        Taskbar.ProgressValue = p.Fraction;
        if (!string.IsNullOrEmpty(p.CurrentItem))
            CurrentItem.Text = Path.GetFileName(p.CurrentItem);
        // In a batch the bar is weighted by archive sizes, so its byte counts and speed are not file
        // bytes: show the current archive's own amounts and leave the speed out.
        var amounts = batch?.Item ?? p;
        SizeText.Text = amounts.TotalBytes > 0 ? $"{Fmt.Bytes(amounts.CompletedBytes)} / {Fmt.Bytes(amounts.TotalBytes)}" : "";

        var left = _eta.Update(_clock.Elapsed.TotalSeconds, p.CompletedBytes, p.TotalBytes);
        if (batch is null && _eta.BytesPerSecond is { } speed)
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
