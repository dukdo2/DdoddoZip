using System.Globalization;
using System.Text.RegularExpressions;

namespace DdoddoZip.Core;

public enum SplitArchiveKind
{
    /// <summary>"name.001", "name.002"...</summary>
    Numbered,
    /// <summary>"name.z01", "name.z02"... followed by the last piece "name.zip".</summary>
    ZipVolumes,
    /// <summary>"name.part1.rar", "name.part2.rar"...</summary>
    RarParts,
}

/// <summary>What is known about a split archive the person picked one piece of.</summary>
/// <param name="OpenedPath">The piece that was picked.</param>
/// <param name="FirstPartPath">The piece to open (".001", ".zip", ".part1.rar").</param>
/// <param name="PartCount">Pieces expected (highest number found; for ZIP volumes the ".zip" counts as the last).</param>
/// <param name="MissingNumbers">Piece numbers that are not on disk (1-based; the ZIP volumes' ".zip" is number PartCount).</param>
/// <param name="MissingFiles">File names of the missing pieces, in order.</param>
public sealed record SplitArchiveInfo(
    SplitArchiveKind Kind,
    string OpenedPath,
    string FirstPartPath,
    int PartCount,
    IReadOnlyList<int> MissingNumbers,
    IReadOnlyList<string> MissingFiles)
{
    public bool IsComplete => MissingNumbers.Count == 0;

    public bool OpenedIsFirstPart =>
        string.Equals(Path.GetFullPath(OpenedPath), Path.GetFullPath(FirstPartPath), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Recognises the pieces of a split archive from file names and finds pieces that are missing next to it.
/// Names only: nothing is opened or read.
/// </summary>
public static class SplitArchiveSet
{
    private static readonly Regex Numbered = new(@"^(?<base>.+)\.(?<n>\d{3})$", RegexOptions.Compiled);
    private static readonly Regex ZipVolume = new(@"^(?<base>.+)\.z(?<n>\d{2,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RarPart = new(@"^(?<base>.+)\.part(?<n>\d+)\.rar$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Null when the file is not part of a split set (or is a plain ".zip" with no ".z01" beside it).</summary>
    public static SplitArchiveInfo? Inspect(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full)!;
        var name = Path.GetFileName(full);

        if (RarPart.Match(name) is { Success: true } r)
            return InspectRar(full, dir, r.Groups["base"].Value, name);
        if (ZipVolume.Match(name) is { Success: true } z)
            return InspectZip(full, dir, z.Groups["base"].Value);
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return InspectZip(full, dir, name[..^4]); // the ".zip" of a ZIP volume set, if ".z01" exists
        if (Numbered.Match(name) is { Success: true } n && n.Groups["n"].Value != "000")
            return InspectNumbered(full, dir, n.Groups["base"].Value, n.Groups["n"].Value.Length);
        return null;
    }

    private static SplitArchiveInfo InspectNumbered(string full, string dir, string baseName, int width)
    {
        var present = NumbersOf(dir, baseName, new Regex($@"^\.(?<n>\d{{{width}}})$"), 1);
        int selected = int.Parse(Numbered.Match(Path.GetFileName(full)).Groups["n"].Value, CultureInfo.InvariantCulture);
        present.Add(selected);
        int count = present.Max();
        string Make(int i) => $"{baseName}.{i.ToString("D" + width, CultureInfo.InvariantCulture)}";
        var missing = Enumerable.Range(1, count).Where(i => !present.Contains(i)).ToList();
        return new SplitArchiveInfo(SplitArchiveKind.Numbered, full, Path.Combine(dir, Make(1)), count,
            missing, missing.Select(Make).ToList());
    }

    private static SplitArchiveInfo? InspectZip(string full, string dir, string baseName)
    {
        var volumes = NumbersOf(dir, baseName, new Regex(@"^\.z(?<n>\d{2,})$", RegexOptions.IgnoreCase), 1);
        var zipPath = Path.Combine(dir, baseName + ".zip");
        bool openedIsVolume = ZipVolume.IsMatch(Path.GetFileName(full));
        if (openedIsVolume)
            volumes.Add(int.Parse(ZipVolume.Match(Path.GetFileName(full)).Groups["n"].Value, CultureInfo.InvariantCulture));
        if (volumes.Count == 0)
            return null; // an ordinary ZIP

        bool hasZip = File.Exists(zipPath);
        int lastVolume = volumes.Max();
        int count = lastVolume + 1; // the ".zip" is the final piece
        string Make(int i) => i == count ? baseName + ".zip" : $"{baseName}.z{i:D2}";
        var missing = Enumerable.Range(1, lastVolume).Where(i => !volumes.Contains(i)).ToList();
        if (!hasZip) missing.Add(count);
        return new SplitArchiveInfo(SplitArchiveKind.ZipVolumes, full, zipPath, count,
            missing, missing.Select(Make).ToList());
    }

    private static SplitArchiveInfo InspectRar(string full, string dir, string baseName, string selectedName)
    {
        var numbers = NumbersOf(dir, baseName, new Regex(@"^\.part(?<n>\d+)\.rar$", RegexOptions.IgnoreCase), 1);
        numbers.Add(int.Parse(RarPart.Match(selectedName).Groups["n"].Value, CultureInfo.InvariantCulture));
        int count = numbers.Max();
        // Keep the zero padding the set uses ("part01" vs "part1"). The first piece on disk tells it
        // best: picking "part10" of an unpadded set must still point at "part1", not "part01".
        var picked = RarPart.Match(selectedName).Groups["n"].Value;
        int width = picked.Length;
        for (int w = 1; w <= picked.Length; w++)
        {
            if (!File.Exists(Path.Combine(dir, $"{baseName}.part{1.ToString("D" + w, CultureInfo.InvariantCulture)}.rar"))) continue;
            width = w;
            break;
        }
        string Make(int i) => $"{baseName}.part{i.ToString("D" + width, CultureInfo.InvariantCulture)}.rar";
        var missing = Enumerable.Range(1, count).Where(i => !numbers.Contains(i)).ToList();
        return new SplitArchiveInfo(SplitArchiveKind.RarParts, full, Path.Combine(dir, Make(1)), count,
            missing, missing.Select(Make).ToList());
    }

    /// <summary>Numbers of the siblings called "baseName" + a suffix matching <paramref name="suffix"/>.</summary>
    private static HashSet<int> NumbersOf(string dir, string baseName, Regex suffix, int minimum)
    {
        var found = new HashSet<int>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, baseName + ".*"))
            {
                var fileName = Path.GetFileName(file);
                if (!fileName.StartsWith(baseName, StringComparison.OrdinalIgnoreCase)) continue;
                var m = suffix.Match(fileName[baseName.Length..]);
                if (m.Success && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= minimum)
                    found.Add(n);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }

    /// <summary>Full paths of the set's pieces that are on disk (for sizing a whole set before opening it).</summary>
    public static IReadOnlyList<string> ExistingPieces(SplitArchiveInfo info)
    {
        var first = info.FirstPartPath;
        IEnumerable<string> paths = info.Kind switch
        {
            SplitArchiveKind.ZipVolumes => ZipPiecePaths(info),
            SplitArchiveKind.Numbered => Enumerable.Range(1, info.PartCount)
                .Select(i => VolumeSplitter.VolumePath(first[..first.LastIndexOf('.')], i)),
            _ => RarPieces(first),
        };
        return paths.Where(File.Exists).ToList();
    }

    private static IEnumerable<string> RarPieces(string firstPart)
    {
        var dir = Path.GetDirectoryName(firstPart)!;
        if (RarPart.Match(Path.GetFileName(firstPart)) is not { Success: true } m) return [firstPart];
        var baseName = m.Groups["base"].Value;
        try
        {
            return Directory.EnumerateFiles(dir, baseName + ".part*.rar")
                .Where(f => RarPart.Match(Path.GetFileName(f)) is { Success: true } p &&
                    p.Groups["base"].Value.Equals(baseName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return [firstPart]; }
    }

    /// <summary>Full paths of a ZIP volume set in file order: ".z01", ".z02"..., then the ".zip".</summary>
    internal static IReadOnlyList<string> ZipPiecePaths(SplitArchiveInfo info)
    {
        var stem = info.FirstPartPath[..^4];
        return [.. Enumerable.Range(1, info.PartCount - 1).Select(i => $"{stem}.z{i:D2}"), info.FirstPartPath];
    }

    /// <summary>
    /// Message for a piece that cannot be opened as it is: missing pieces, or not the first piece.
    /// Null when the set is complete and the picked file is the one to open.
    /// </summary>
    public static string? Describe(SplitArchiveInfo info)
    {
        var first = Path.GetFileName(info.FirstPartPath);
        // A ZIP set is opened from its ".zip", which is the last piece, so "first file" would mislead.
        bool zip = info.Kind == SplitArchiveKind.ZipVolumes;
        if (!info.IsComplete)
            return CoreStrings.S(zip ? "Core_SplitMissingZip" : "Core_SplitMissing",
                info.PartCount, string.Join(", ", info.MissingFiles), first);
        if (!info.OpenedIsFirstPart)
            return CoreStrings.S(zip ? "Core_SplitOpenZip" : "Core_SplitNotFirst", info.PartCount, first);
        return null;
    }
}
