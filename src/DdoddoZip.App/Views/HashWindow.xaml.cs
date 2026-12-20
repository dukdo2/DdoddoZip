using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DdoddoZip.App.Services;
using DdoddoZip.Core;

namespace DdoddoZip.App.Views;

/// <summary>
/// SHA-256 / MD5 of one file inside the archive. The file is unpacked to a temporary folder (which is
/// removed afterwards), hashed, and the result can be copied or compared with a pasted value.
/// </summary>
public partial class HashWindow : Window
{
    private const int Sha256HexLength = 64;
    private const int Md5HexLength = 32;

    private readonly ArchiveSession _session;
    private readonly ArchiveEntry _entry;
    private CancellationTokenSource? _cts;
    private FileHashes? _hashes;
    private bool _running;

    private HashWindow(ArchiveSession session, ArchiveEntry entry)
    {
        InitializeComponent();
        _session = session;
        _entry = entry;
        FileNameText.Text = entry.Name;
        FileInfoText.Text = $"{entry.Path}  ·  {Fmt.Bytes(entry.Size)}";
        Loaded += async (_, _) => await RunAsync();
    }

    public static void Show(Window? owner, ArchiveSession session, ArchiveEntry entry)
    {
        var w = new HashWindow(session, entry);
        if (owner is { IsVisible: true }) w.Owner = owner;
        else { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.ShowInTaskbar = true; }
        w.ShowDialog();
    }

    private async Task RunAsync()
    {
        _hashes = null;
        ShaBox.Text = Md5Box.Text = "";
        ShaCopy.IsEnabled = Md5Copy.IsEnabled = false;
        Refresh(isSha: true);
        Refresh(isSha: false);

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetRunning(true);
        Bar.IsIndeterminate = true;
        StatusText.Text = LocalizationManager.S("Hash_Extracting");
        StatusText.ClearValue(TextBlock.ForegroundProperty);

        var temp = TempFiles.NewFolder();
        try
        {
            var extractProgress = new Progress<ArchiveProgress>(p =>
            {
                Bar.IsIndeterminate = false;
                Bar.Value = p.Fraction * 50; // unpacking is the first half of the bar
            });
            var options = new ExtractOptions
            {
                Destination = temp, Indices = [_entry.Index], BaseFolder = Path.GetDirectoryName(_entry.Path) ?? "",
                FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite, Password = _session.Password,
            };
            var interaction = new WpfInteraction(this);
            var result = await Task.Run(() => _session.Extract(options, interaction, extractProgress, ct), ct);
            ct.ThrowIfCancellationRequested();

            var file = Directory.EnumerateFiles(temp).FirstOrDefault();
            if (result.HasProblems || file is null)
            {
                Fail(LocalizationManager.S("Hash_Failed"));
                return;
            }

            StatusText.Text = LocalizationManager.S("Hash_Calculating");
            long length = new FileInfo(file).Length;
            var hashProgress = new Progress<long>(read =>
            {
                Bar.IsIndeterminate = false;
                Bar.Value = 50 + (length == 0 ? 50 : 50.0 * read / length);
            });
            FileHashes hashes;
            await using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
                hashes = await FileHashCalculator.ComputeAsync(fs, hashProgress, ct);

            _hashes = hashes;
            ShaBox.Text = hashes.Sha256;
            Md5Box.Text = hashes.Md5;
            ShaCopy.IsEnabled = Md5Copy.IsEnabled = true;
            Bar.IsIndeterminate = false;
            Bar.Value = 100;
            StatusText.Text = LocalizationManager.S("Hash_Done");
            Refresh(isSha: true);
            Refresh(isSha: false);
        }
        catch (OperationCanceledException)
        {
            Bar.IsIndeterminate = false;
            Bar.Value = 0;
            StatusText.Text = LocalizationManager.S("Hash_Cancelled");
        }
        catch (ArchiveException ex)
        {
            Fail(LocalizationManager.S("Hash_Failed") + " " + Operation.Friendly(ex));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(LocalizationManager.S("Hash_Failed") + " " + ex.Message);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            SetRunning(false);
        }
    }

    private void Fail(string message)
    {
        Bar.IsIndeterminate = false;
        Bar.Value = 0;
        StatusText.Text = message;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
    }

    private void SetRunning(bool running)
    {
        _running = running;
        RunButton.Content = LocalizationManager.S(running ? "Common_Cancel" : "Hash_Recalc");
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_running) _cts?.Cancel();
        else await RunAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _cts?.Cancel();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string kind } button || _hashes is not { } h) return;
        var text = kind == "sha" ? h.Sha256 : h.Md5;
        string label;
        try
        {
            Clipboard.SetText(text);
            label = LocalizationManager.S("Hash_Copied");
        }
        catch (COMException) { label = LocalizationManager.S("Hash_CopyFailed"); } // clipboard held by another program
        button.Content = label;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            button.Content = LocalizationManager.S("Hash_Copy");
        };
        timer.Start();
    }

    private void Expected_Changed(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox { Tag: string kind }) Refresh(kind == "sha");
    }

    /// <summary>Shows match / mismatch for one of the two compare boxes.</summary>
    private void Refresh(bool isSha)
    {
        var expectedBox = isSha ? ShaExpected : Md5Expected;
        var result = isSha ? ShaResult : Md5Result;
        var expected = expectedBox.Text;

        if (FileHashCalculator.Normalize(expected).Length == 0)
        {
            result.Visibility = Visibility.Collapsed;
            return;
        }
        result.Visibility = Visibility.Visible;

        if (_hashes is not { } h)
        {
            result.Text = LocalizationManager.S("Hash_WaitCompare");
            result.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
            return;
        }

        var actual = isSha ? h.Sha256 : h.Md5;
        if (FileHashCalculator.CompareHex(actual, expected))
        {
            result.Text = "✓ " + LocalizationManager.S("Hash_Match");
            result.SetResourceReference(TextBlock.ForegroundProperty, "Success");
            return;
        }

        // A value of the wrong length is most likely the other kind of hash (or a cut-off paste): tell the person.
        int want = isSha ? Sha256HexLength : Md5HexLength;
        int got = FileHashCalculator.Normalize(expected).Length;
        if (got != want)
        {
            result.Text = "✕ " + LocalizationManager.S("Hash_MismatchLength", got.ToString(), want.ToString());
            result.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        }
        else
        {
            result.Text = "✕ " + LocalizationManager.S("Hash_Mismatch");
            result.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        }
    }
}
