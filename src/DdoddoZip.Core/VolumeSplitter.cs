using System.Globalization;

namespace DdoddoZip.Core;

/// <summary>
/// Cuts a finished archive into numbered pieces ("name.zip.001", ".002", ...). The pieces are the
/// archive's bytes in order, the layout <see cref="SplitArchiveSet"/> and 7-Zip understand.
/// </summary>
public static class VolumeSplitter
{
    /// <summary>Smallest piece the engine accepts. The app asks for at least 1 MB.</summary>
    public const long MinVolumeSize = 64 * 1024;

    /// <summary>Three-digit numbering ends at ".999".</summary>
    public const int MaxVolumes = 999;

    private const int BufferSize = 1 << 20;

    public static string VolumePath(string destination, int number) =>
        destination + "." + number.ToString("D3", CultureInfo.InvariantCulture);

    public static void ValidateVolumeSize(long volumeSize)
    {
        if (volumeSize < MinVolumeSize)
            throw new ArchiveException(ArchiveErrorKind.Unsupported, CoreStrings.S("Core_SplitTooSmall", MinVolumeSize / 1024));
    }

    /// <summary>The pieces of <paramref name="destination"/> already on disk, in number order.</summary>
    public static IReadOnlyList<string> ExistingVolumes(string destination)
    {
        var full = Path.GetFullPath(destination);
        var dir = Path.GetDirectoryName(full);
        var name = Path.GetFileName(full);
        if (dir is null || !Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, name + ".*")
            .Where(f => IsVolumeOf(f, full))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>True for "destination.001" to "destination.999".</summary>
    public static bool IsVolumeOf(string path, string destination)
    {
        if (path.Length != destination.Length + 4 ||
            !path.StartsWith(destination, StringComparison.OrdinalIgnoreCase) ||
            path[destination.Length] != '.')
            return false;
        var digits = path.AsSpan(destination.Length + 1);
        return char.IsAsciiDigit(digits[0]) && char.IsAsciiDigit(digits[1]) && char.IsAsciiDigit(digits[2]) &&
               !digits.SequenceEqual("000");
    }

    /// <summary>
    /// Writes <paramref name="sourceFile"/> as pieces of <paramref name="destination"/> and returns their
    /// paths. All pieces are written under temporary names first; only then do they take the real
    /// names, and pieces of an older set with the same name are removed (a leftover ".005" would be
    /// read as part of the new set). A cancelled or failed run changes nothing.
    /// </summary>
    public static IReadOnlyList<string> Split(
        string sourceFile,
        string destination,
        long volumeSize,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken ct = default)
    {
        ValidateVolumeSize(volumeSize);
        destination = Path.GetFullPath(destination);

        var parts = new List<string>();
        var temps = new List<string>();
        try
        {
            using (var source = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
            {
                long total = source.Length;
                long count = Math.Max(1, total / volumeSize + (total % volumeSize == 0 ? 0 : 1));
                if (count > MaxVolumes)
                    throw new ArchiveException(ArchiveErrorKind.Unsupported, CoreStrings.S("Core_SplitTooMany", count, MaxVolumes));

                var buffer = new byte[BufferSize];
                long copied = 0;
                var tag = Guid.NewGuid().ToString("N")[..8];
                for (int number = 1; number <= count; number++)
                {
                    var part = VolumePath(destination, number);
                    var temp = $"{part}.{tag}.ddz-tmp";
                    using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize);
                    parts.Add(part);
                    temps.Add(temp);

                    long left = Math.Min(volumeSize, total - copied);
                    while (left > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                        if (n == 0) throw new EndOfStreamException();
                        output.Write(buffer, 0, n);
                        left -= n;
                        copied += n;
                        progress?.Report(new ArchiveProgress((ulong)copied, (ulong)total, part));
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            Commit(temps, parts, destination);
            return parts;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveException(ArchiveErrorKind.Io, CoreStrings.S("Core_ArchiveWriteFailDisk", e.Message), e);
        }
        finally
        {
            foreach (var temp in temps) TryDelete(temp); // already renamed when everything went well
        }
    }

    /// <summary>Gives the temporary pieces their names; puts the old set back if any rename fails.</summary>
    private static void Commit(List<string> temps, List<string> parts, string destination)
    {
        var backups = new List<(string Original, string Backup)>();
        var placed = new List<string>();
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..8];
            foreach (var old in ExistingVolumes(destination))
            {
                var backup = $"{old}.{tag}.ddz-tmp";
                File.Move(old, backup);
                backups.Add((old, backup));
            }
            for (int i = 0; i < temps.Count; i++)
            {
                File.Move(temps[i], parts[i]);
                placed.Add(parts[i]);
            }
        }
        catch
        {
            foreach (var part in placed) TryDelete(part);
            foreach (var (original, backup) in backups)
            {
                try { File.Move(backup, original); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }

        foreach (var (_, backup) in backups) TryDelete(backup);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
