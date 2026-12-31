using System.Text;
using System.Windows;
using DdoddoZip.App.Views;
using DdoddoZip.Core;

namespace DdoddoZip.App.Services;

/// <summary>
/// Runs the Explorer right-click commands without the main window:
///   --quickzip / --quick7z      compress next to the selection, automatic name
///   --compress                  compress window (S3)
///   --extract-here              extract straight into the archive's folder
///   --extract-folder            extract into a folder named after each archive
///   --extract                   extract window (S4)
/// The selection comes as "--list &lt;file&gt;" (UTF-8, one path per line) or as plain arguments.
/// Several archives are extracted as a batch: a failed one is reported at the end, not a stop.
/// </summary>
public static class ShellCommandRunner
{
    public static bool IsShellCommand(string? arg) => arg is
        "--quickzip" or "--quick7z" or "--compress" or "--extract-here" or "--extract-folder" or "--extract";

    public static async Task RunAsync(string command, string[] args)
    {
        var paths = ReadPaths(args);
        if (paths.Count == 0) return;

        // The pieces of one split set, selected together, are one archive.
        if (paths.Count > 1 && command.StartsWith("--extract", StringComparison.Ordinal))
        {
            paths = BatchExtract.Group(paths);
            if (paths.Count > 1)
            {
                switch (command)
                {
                    case "--extract-here": await RunBatch(null, paths, new(null, FolderMode.Never, OverwriteMode.Ask), openAfter: false, reportSuccess: false); break;
                    case "--extract-folder": await RunBatch(null, paths, new(null, FolderMode.Always, OverwriteMode.Ask), openAfter: false, reportSuccess: false); break;
                    case "--extract": await ExtractBatchWithDialog(null, paths); break;
                }
                return;
            }
        }

        switch (command)
        {
            case "--quickzip": await QuickCompress(paths, ArchiveKind.Zip); break;
            case "--quick7z": await QuickCompress(paths, ArchiveKind.SevenZip); break;
            case "--compress": await CompressWithDialog(paths); break;
            case "--extract-here": await ExtractOne(paths[0], FolderMode.Never, OverwriteMode.Ask, null, openAfter: false); break;
            case "--extract-folder": await ExtractOne(paths[0], FolderMode.Always, OverwriteMode.Ask, null, openAfter: false); break;
            case "--extract": await ExtractWithDialog(paths[0]); break;
        }
    }

    private static List<string> ReadPaths(string[] args)
    {
        var paths = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--list" && i + 1 < args.Length)
            {
                var list = args[++i];
                try
                {
                    paths.AddRange(File.ReadAllLines(list, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l)));
                    File.Delete(list);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            else
            {
                paths.Add(args[i]);
            }
        }
        return paths;
    }

    private static async Task QuickCompress(List<string> sources, ArchiveKind kind)
    {
        var title = LocalizationManager.S("Main_Compressing", NamePolicy.QuickArchiveBaseName(sources) + ArchiveKindInfo.Extension(kind));
        var result = await Operation.RunAsync(null, title,
            (p, _, ct) => Compressor.QuickArchive(sources, kind, p, ct), LocalizationManager.S("Main_CompressFailed"));
        if (result is not null)
            ShellNative.SelectInExplorer(result.OutputPath);
    }

    private static async Task CompressWithDialog(List<string> sources)
    {
        var req = CompressWindow.Ask(null, sources);
        if (req is null) return;
        var result = await Operation.RunAsync(null, LocalizationManager.S("Main_Compressing", Path.GetFileName(req.Destination)),
            (p, _, ct) => Compressor.Compress(sources, req.Destination, req.Options, p, ct), LocalizationManager.S("Main_CompressFailed"));
        if (result is not null)
            ShellNative.SelectInExplorer(result.OutputPath);
    }

    private static async Task ExtractWithDialog(string archive)
    {
        // Open the archive to fill in the dialog (file count, whether a folder is needed).
        (int Files, bool SingleRoot, string? Password)? info;
        try
        {
            var interaction = new WpfInteraction(null);
            info = await Task.Run(() =>
            {
                using var s = ArchiveSession.Open(archive, null, interaction);
                return ((int, bool, string?)?)(s.Entries.Count(e => !e.IsDirectory), s.HasSingleRoot(), s.Password);
            });
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ArchiveException e)
        {
            ErrorWindow.Show(null, LocalizationManager.S("Main_CantOpen"), Operation.Friendly(e), e.ToString(), Path.GetFileName(archive));
            return;
        }

        var (files, singleRoot, password) = info!.Value;
        var req = ExtractWindow.Ask(null, archive, files, files, singleRoot);
        if (req is null) return;
        await ExtractOne(archive, req.FolderMode, req.Overwrite, req.Destination, req.OpenAfter, password);
    }

    /// <param name="destination">Null = the folder the archive is in.</param>
    private static async Task ExtractOne(
        string archive, FolderMode folderMode, OverwriteMode overwrite, string? destination,
        bool openAfter, string? password = null)
    {
        var name = Path.GetFileName(archive);
        var options = new ExtractOptions
        {
            Destination = destination ?? Path.GetDirectoryName(Path.GetFullPath(archive))!,
            FolderMode = folderMode,
            Overwrite = overwrite,
        };
        var openOptions = new ArchiveOpenOptions { Password = password };

        var result = await Operation.RunAsync(null, LocalizationManager.S("Main_Extracting", name), (p, ia, ct) =>
        {
            using var session = ArchiveSession.Open(archive, openOptions, ia, ct, p);
            var r = session.Extract(options, ia, p, ct);
            return new Outcome(r, session.Entries.Count(e => !e.IsDirectory));
        }, LocalizationManager.S("ShellCmd_ExtractFailNamed", name));

        if (result is null) return; // cancelled or failed
        if (result.Result.HasProblems)
            ErrorWindow.ShowProblems(null, LocalizationManager.S("ShellCmd_ExtractFailNamed", name), result.Result, result.TotalFiles);
        if (openAfter && Directory.Exists(result.Result.OutputDirectory))
            ShellNative.OpenWithShell(result.Result.OutputDirectory);
    }

    /// <summary>Several archives dropped on the window or passed together: confirm, then extract in turn.</summary>
    public static async Task ExtractBatchWithDialog(Window? owner, IReadOnlyList<string> archives)
    {
        var req = ExtractWindow.AskBatch(owner, archives);
        if (req is null) return;
        await RunBatch(owner, archives, new(req.Destination, req.FolderMode, req.Overwrite), req.OpenAfter, reportSuccess: true);
    }

    /// <param name="reportSuccess">False for the one-click right-click commands, which stay quiet when everything worked.</param>
    private static async Task RunBatch(
        Window? owner, IReadOnlyList<string> archives, BatchExtractSettings settings, bool openAfter, bool reportSuccess)
    {
        var result = await Operation.RunAsync(owner, LocalizationManager.S("Batch_Extracting", archives.Count.ToString("N0")),
            (p, ia, ct) => BatchExtract.Run(archives, settings, ia, (IProgress<BatchProgress>)p, ct),
            LocalizationManager.S("Main_ExtractIncomplete"));
        if (result is null) return; // cancelled

        if (result.Failures.Count > 0)
        {
            ErrorWindow.ShowBatch(owner, result);
        }
        else if (reportSuccess)
        {
            var message = LocalizationManager.S("Batch_AllDone", result.Succeeded.ToString("N0"));
            var title = LocalizationManager.S("Batch_ResultTitle");
            if (owner is { IsVisible: true }) MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
            else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        var folder = settings.Destination ?? Path.GetDirectoryName(Path.GetFullPath(archives[0]));
        if (openAfter && result.Succeeded > 0 && Directory.Exists(folder))
            ShellNative.OpenWithShell(folder);
    }

    private sealed record Outcome(ExtractResult Result, int TotalFiles);
}
