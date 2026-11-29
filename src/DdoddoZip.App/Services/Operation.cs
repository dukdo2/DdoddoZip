using System.Windows;
using DdoddoZip.App.Views;
using DdoddoZip.Core;

namespace DdoddoZip.App.Services;

/// <summary>
/// Runs a long archive job on a background thread with the S5 progress window,
/// answering password/overwrite questions on the UI thread, and turning errors into S8.
/// </summary>
public static class Operation
{
    public static async Task<T?> RunAsync<T>(
        Window? owner,
        string title,
        Func<IProgress<ArchiveProgress>, IArchiveInteraction, CancellationToken, T> work,
        string failureTitle) where T : class
    {
        var progressWindow = new ProgressWindow(title);
        if (owner is { IsVisible: true })
        {
            progressWindow.Owner = owner;
            progressWindow.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            owner.IsEnabled = false;
        }

        using var cts = new CancellationTokenSource();
        progressWindow.CancelRequested += cts.Cancel;
        var interaction = new WpfInteraction(progressWindow);
        progressWindow.Show();

        try
        {
            return await Task.Run(() => work(progressWindow, interaction, cts.Token));
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ArchiveException e)
        {
            progressWindow.CloseQuietly();
            ErrorWindow.Show(owner, failureTitle, Friendly(e), e.ToString());
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            progressWindow.CloseQuietly();
            ErrorWindow.Show(owner, failureTitle, LocalizationManager.S("Op_IoError") + " " + e.Message, e.ToString());
            return null;
        }
        finally
        {
            progressWindow.CloseQuietly();
            if (owner is not null)
            {
                owner.IsEnabled = true;
                owner.Activate();
            }
        }
    }

    public static string Friendly(ArchiveException e) => e.Kind switch
    {
        ArchiveErrorKind.NotArchive => LocalizationManager.S("Op_NotArchive"),
        ArchiveErrorKind.WrongPassword => LocalizationManager.S("Op_WrongPassword"),
        ArchiveErrorKind.EngineMissing => LocalizationManager.S("Op_EngineMissing"),
        _ => e.Message,
    };
}

/// <summary>Asks the person through dialogs; safe to call from the worker thread.</summary>
public sealed class WpfInteraction(Window? owner) : IArchiveInteraction
{
    private System.Windows.Threading.Dispatcher Ui => owner?.Dispatcher ?? Application.Current.Dispatcher;

    public string? AskPassword(string archivePath, bool previousWasWrong) =>
        Ui.Invoke(() => PasswordWindow.Ask(owner, archivePath, previousWasWrong));

    public OverwriteDecision AskOverwrite(OverwriteRequest request) =>
        Ui.Invoke(() => OverwriteWindow.Ask(owner, request));
}
