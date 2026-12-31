using System.Text;
using System.Windows;
using DdoddoZip.App.Services;
using DdoddoZip.Core;

namespace DdoddoZip.App.Views;

/// <summary>S8: what went wrong in plain words, plus copyable details.</summary>
public partial class ErrorWindow : Window
{
    private ErrorWindow()
    {
        InitializeComponent();
    }

    public static void Show(Window? owner, string title, string headline, string? details = null, string? advice = null)
    {
        var w = new ErrorWindow { Title = title };
        if (owner is { IsVisible: true }) w.Owner = owner;
        else { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.ShowInTaskbar = true; }
        w.Headline.Text = headline;
        w.Advice.Text = advice ?? "";
        w.Advice.Visibility = string.IsNullOrEmpty(advice) ? Visibility.Collapsed : Visibility.Visible;
        w.Details.Text = details ?? "";
        w.DetailsButton.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
        w.ShowDialog();
    }

    public static void ShowException(Window? owner, Exception e) =>
        Show(owner, LocalizationManager.S("Common_Brand"), LocalizationManager.S("Err_Unexpected"), e.ToString(), LocalizationManager.S("Err_UnexpectedAdvice"));

    /// <summary>Summary after an extract/test that finished with some failed or blocked files.</summary>
    public static void ShowProblems(Window? owner, string title, ExtractResult r, int totalFiles)
    {
        var failed = r.Failures.Count + r.BlockedPaths.Count;
        string headline, advice;
        if (r.Failures.Count > 0 && r.Failures.All(f => f.Kind == ArchiveErrorKind.WrongPassword))
        {
            headline = LocalizationManager.S("Err_WrongPassword", r.Failures.Count.ToString("N0"));
            advice = LocalizationManager.S("Err_WrongPasswordAdvice");
        }
        else if (r.Failures.Count == 0)
        {
            headline = LocalizationManager.S("Err_Blocked", r.BlockedPaths.Count.ToString("N0"));
            advice = LocalizationManager.S("Err_BlockedAdvice");
        }
        else if (r.Failures.All(f => f.Kind == ArchiveErrorKind.Io))
        {
            // Disk-side trouble (no permission, name too long, file in use): the archive itself is fine.
            headline = LocalizationManager.S("Err_SaveFail", r.Failures.Count.ToString("N0"));
            advice = LocalizationManager.S("Err_SaveFailAdvice");
        }
        else
        {
            headline = LocalizationManager.S("Err_Corrupt", failed.ToString("N0"));
            var ok = Math.Max(0, totalFiles - failed);
            advice = LocalizationManager.S("Err_CorruptAdvice", ok.ToString("N0"));
        }

        var sb = new StringBuilder();
        foreach (var f in r.Failures) sb.AppendLine(LocalizationManager.S("Err_LogFailed", f.Path, f.Message));
        foreach (var b in r.BlockedPaths) sb.AppendLine(LocalizationManager.S("Err_LogBlocked", b));
        Show(owner, title, headline, sb.ToString(), advice);
    }

    /// <summary>Summary of a batch extraction in which at least one archive failed.</summary>
    public static void ShowBatch(Window? owner, BatchExtractResult r)
    {
        var (headline, advice, details) = BatchSummary(r);
        Show(owner, LocalizationManager.S("Batch_ResultTitle"), headline, details, advice);
    }

    internal static (string Headline, string Advice, string Details) BatchSummary(BatchExtractResult r)
    {
        const int Listed = 8; // the rest are in the details box, which scrolls
        var lines = r.Failures.Take(Listed).Select(f => $"• {Path.GetFileName(f.ArchivePath)}: {f.Reason}").ToList();
        if (r.Failures.Count > Listed)
            lines.Add(LocalizationManager.S("Batch_More", (r.Failures.Count - Listed).ToString("N0")));

        var details = new StringBuilder();
        foreach (var f in r.Failures)
            details.AppendLine(f.ArchivePath).AppendLine(f.Details).AppendLine();

        return (LocalizationManager.S("Batch_Summary", r.Succeeded.ToString("N0"), r.Failures.Count.ToString("N0")),
            string.Join(Environment.NewLine, lines), details.ToString());
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        bool show = Details.Visibility != Visibility.Visible;
        Details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Content = show ? LocalizationManager.S("Err_DetailsUp") : LocalizationManager.S("Err_DetailsDown");
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Close();
}
