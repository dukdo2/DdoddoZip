using System.Text.RegularExpressions;
using DdoddoZip.Core;

namespace DdoddoZip.App.Services;

/// <param name="Destination">Null = the folder each archive is in.</param>
public sealed record BatchExtractSettings(string? Destination, FolderMode FolderMode, OverwriteMode Overwrite);

/// <summary>Where a batch is: which archive, and how much of all the archives has been read.</summary>
/// <param name="Index">1-based.</param>
/// <param name="CompletedBytes">Weighted by archive size on disk, so it only moves forward.</param>
/// <param name="Item">Progress inside the current archive.</param>
public readonly record struct BatchProgress(
    int Index, int Count, string ArchiveName, ulong CompletedBytes, ulong TotalBytes, ArchiveProgress Item);

/// <param name="Reason">One line for the summary.</param>
/// <param name="Details">Every failed file, or the full exception.</param>
public sealed record BatchFailure(string ArchivePath, string Reason, string Details);

public sealed record BatchExtractResult(int Succeeded, IReadOnlyList<BatchFailure> Failures);

/// <summary>Extracting several archives one after another: one broken archive does not stop the rest.</summary>
public static class BatchExtract
{
    // Old-style RAR pieces: "name.r00", "name.r01"... after "name.rar".
    private static readonly Regex OldRarPiece = new(@"^\.r\d{2,}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>An archive, or a later piece of a split archive whose first piece is there.</summary>
    public static bool IsArchiveOrPiece(string path)
    {
        if (ArchiveTypes.LooksLikeArchive(path)) return true;
        if (!File.Exists(path)) return false;
        if (OldRarOwner(path) is not null) return true;
        return SplitArchiveSet.Inspect(path) is { } split && File.Exists(split.FirstPartPath);
    }

    /// <summary>
    /// One path per archive to extract, in the order given: the pieces of one split set ("c.zip",
    /// "c.z01", "c.z02") collapse into the piece that opens the set. A set whose first piece is
    /// missing keeps a given piece, so opening it explains what is missing.
    /// </summary>
    public static List<string> Group(IEnumerable<string> paths)
    {
        var order = new List<string>();
        var sets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // set → path to open
        foreach (var given in paths)
        {
            var full = Path.GetFullPath(given);
            var first = OldRarOwner(full) ?? (File.Exists(full) ? SplitArchiveSet.Inspect(full)?.FirstPartPath : null) ?? full;
            var open = File.Exists(first) ? first : full;
            if (sets.TryAdd(first, open)) order.Add(first);
        }
        return order.Select(key => sets[key]).ToList();
    }

    /// <summary>
    /// Extracts every archive. A failure (damaged, wrong or no password, missing piece, disk error)
    /// is recorded and the next one goes on. Only <paramref name="ct"/> or cancelling an overwrite
    /// question stops everything, with <see cref="OperationCanceledException"/>.
    /// </summary>
    public static BatchExtractResult Run(
        IReadOnlyList<string> archives,
        BatchExtractSettings settings,
        IArchiveInteraction? interaction = null,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sizes = archives.Select(SizeOnDisk).ToList();
        ulong total = 0;
        foreach (var s in sizes) total += s;

        var answers = interaction is null ? null : new BatchInteraction(interaction);
        var failures = new List<BatchFailure>();
        int succeeded = 0;
        ulong done = 0;

        for (int i = 0; i < archives.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var archive = archives[i];
            var item = new ItemProgress(progress, i + 1, archives.Count, Path.GetFileName(archive), done, sizes[i], total);
            item.Report(default); // show the name before opening: a big TAR.GZ takes a while
            if (answers is not null) answers.PasswordDeclined = false;

            try
            {
                var result = ExtractOne(archive, settings, answers, item, ct);
                if (result.HasProblems)
                    failures.Add(Describe(archive, result));
                else
                    succeeded++;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && answers is { PasswordDeclined: true })
            {
                var reason = LocalizationManager.S("Batch_NoPassword");
                failures.Add(new BatchFailure(archive, reason, reason));
            }
            catch (ArchiveException e)
            {
                failures.Add(new BatchFailure(archive, Operation.Friendly(e), e.ToString()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                failures.Add(new BatchFailure(archive, LocalizationManager.S("Op_IoError") + " " + e.Message, e.ToString()));
            }
            done += sizes[i];
        }
        return new BatchExtractResult(succeeded, failures);
    }

    private static ExtractResult ExtractOne(
        string archive, BatchExtractSettings settings, IArchiveInteraction? interaction, ItemProgress progress, CancellationToken ct)
    {
        // Opening "x.tar.gz" unpacks its TAR first: give each of the two steps half of the bar.
        bool twoSteps = ArchiveSession.IsCompoundTar(archive);
        progress.Range(0, twoSteps ? 0.5 : 1);
        using var session = ArchiveSession.Open(archive, null, interaction, ct, progress);
        progress.Range(twoSteps ? 0.5 : 0, 1);
        return session.Extract(new ExtractOptions
        {
            Destination = settings.Destination ?? Path.GetDirectoryName(Path.GetFullPath(archive))!,
            FolderMode = settings.FolderMode,
            Overwrite = settings.Overwrite,
        }, interaction, progress, ct);
    }

    private static BatchFailure Describe(string archive, ExtractResult r)
    {
        var count = (r.Failures.Count + r.BlockedPaths.Count).ToString("N0");
        var reason = r.Failures.Count > 0 && r.Failures.All(f => f.Kind == ArchiveErrorKind.WrongPassword)
            ? LocalizationManager.S("Err_WrongPassword", count)
            : LocalizationManager.S("Batch_SomeFailed", count);
        var details = string.Join(Environment.NewLine,
            r.Failures.Select(f => LocalizationManager.S("Err_LogFailed", f.Path, f.Message))
                .Concat(r.BlockedPaths.Select(b => LocalizationManager.S("Err_LogBlocked", b))));
        return new BatchFailure(archive, reason, details);
    }

    private static string? OldRarOwner(string path)
    {
        if (!OldRarPiece.IsMatch(Path.GetExtension(path))) return null;
        var rar = Path.ChangeExtension(Path.GetFullPath(path), ".rar");
        return File.Exists(rar) ? rar : null;
    }

    private static ulong SizeOnDisk(string archive)
    {
        try
        {
            var pieces = File.Exists(archive) && SplitArchiveSet.Inspect(archive) is { } split
                ? SplitArchiveSet.ExistingPieces(split)
                : [archive];
            long size = 0;
            foreach (var p in pieces)
                if (File.Exists(p)) size += new FileInfo(p).Length;
            return (ulong)Math.Max(1, size); // never zero: every archive moves the bar
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 1; }
    }

    /// <summary>Turns progress inside one archive into progress of the batch. Called from the worker thread.</summary>
    private sealed class ItemProgress(
        IProgress<BatchProgress>? target, int index, int count, string name, ulong before, ulong size, ulong total)
        : IProgress<ArchiveProgress>
    {
        private double _from;
        private double _to = 1;
        private double _reached;

        public void Range(double from, double to) => (_from, _to) = (from, to);

        public void Report(ArchiveProgress value)
        {
            _reached = Math.Max(_reached, _from + (_to - _from) * value.Fraction);
            target?.Report(new BatchProgress(index, count, name, before + (ulong)(size * _reached), total, value));
        }
    }

    /// <summary>Notes a declined password, and keeps "apply to all" for the archives that follow.</summary>
    private sealed class BatchInteraction(IArchiveInteraction inner) : IArchiveInteraction
    {
        private OverwriteDecision? _forAll;

        public bool PasswordDeclined { get; set; }

        public string? AskPassword(string archivePath, bool previousWasWrong)
        {
            var answer = inner.AskPassword(archivePath, previousWasWrong);
            if (answer is null) PasswordDeclined = true;
            return answer;
        }

        public OverwriteDecision AskOverwrite(OverwriteRequest request)
        {
            if (_forAll is { } remembered) return remembered;
            var decision = inner.AskOverwrite(request);
            if (decision.ApplyToAll && decision.Choice != OverwriteChoice.Cancel) _forAll = decision;
            return decision;
        }
    }
}
