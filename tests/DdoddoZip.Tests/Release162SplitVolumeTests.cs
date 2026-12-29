using System.Collections;
using System.Globalization;
using System.Resources;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DdoddoZip.App.Services;
using DdoddoZip.Core;
using DdoddoZip.Core.Interop;

namespace DdoddoZip.Tests;

/// <summary>v1.6.2: opening split ZIP (".z01" + ".zip") and RAR (".partN.rar") sets.</summary>
public class Release162SplitVolumeTests
{
    private const int Piece = 40_000;

    private static List<(string Name, byte[] Data)> SampleFiles(string prefix = "") =>
    [
        (prefix + "readme.txt", Encoding.UTF8.GetBytes("또또집 split test")),
        (prefix + "sub\\big.bin", RandomNumberGenerator.GetBytes(100_000)), // runs over several pieces
        (prefix + "empty.txt", []),
        (prefix + "sub\\small.bin", RandomNumberGenerator.GetBytes(5_000)),
    ];

    private static List<string> Make(string format, TempDir dir, IReadOnlyList<(string, byte[])> files) => format switch
    {
        "zip" => SplitFixtures.Zip(dir["set.zip"], files, Piece),
        "rar5" => SplitFixtures.Rar5(dir["set"], files, Piece),
        "rar4" => SplitFixtures.Rar4(dir["set"], files, Piece),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>The file to open: the ".zip" (last piece) or "part1".</summary>
    private static string Base(string format, List<string> pieces) => format == "zip" ? pieces[^1] : pieces[0];

    /// <summary>Fails with IOException while anyone still holds the file.</summary>
    private static void AssertNotHeld(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
    }

    private static void AssertExtracts(ArchiveSession session, TempDir dir, IReadOnlyList<(string Name, byte[] Data)> files,
        IArchiveInteraction? interaction = null)
    {
        var output = dir["out"];
        var result = session.Extract(new ExtractOptions
        {
            Destination = output, FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite,
        }, interaction);

        Assert.True(!result.HasProblems, string.Join(" / ", result.Failures.Select(f => $"{f.Path}: {f.Message}")));
        Assert.Equal(files.Count, result.FilesWritten);
        foreach (var (name, data) in files)
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(output, name)));
    }

    // ---- the volume callback -------------------------------------------------------------

    private static OpenCallback Callback(string? basePath, CancellationToken ct = default) =>
        new(basePath ?? "x", null, false, null, ct, basePath);

    private static byte[] ReadAll(IInStream stream, int length)
    {
        var buffer = Marshal.AllocHGlobal(length + 1);
        var processed = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Assert.Equal(HResult.S_OK, stream.Read(buffer, (uint)length, processed));
            var result = new byte[Marshal.ReadInt32(processed)];
            Marshal.Copy(buffer, result, 0, result.Length);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            Marshal.FreeHGlobal(processed);
        }
    }

    [Fact]
    public void GetStreamOpensTheNextPieceAndDisposeReleasesIt()
    {
        using var dir = new TempDir();
        var basePath = dir.WriteText("a.zip", "base");
        var piece = dir.WriteText("a.z01", "first piece");

        var callback = Callback(basePath);
        Assert.Equal(HResult.S_OK, callback.GetStream("a.z01", out var stream));
        Assert.Equal("first piece", Encoding.UTF8.GetString(ReadAll(stream!, 64)));
        Assert.Throws<IOException>(() => AssertNotHeld([piece])); // really open until disposed

        callback.Dispose();

        AssertNotHeld([piece]);
        File.Delete(piece);
        Assert.False(File.Exists(piece));
    }

    [Fact]
    public void GetStreamAnswersFalseForAPieceThatIsNotThere()
    {
        using var dir = new TempDir();
        using var callback = Callback(dir.WriteText("a.zip", "base"));

        Assert.Equal(HResult.S_FALSE, callback.GetStream("a.z02", out var stream));
        Assert.Null(stream);
        Assert.Equal(HResult.S_FALSE, callback.GetStream("a.z02", out _));
        Assert.Equal(["a.z02"], callback.MissingVolumes);
        Assert.Null(callback.VolumeError);
    }

    [Theory]
    [InlineData("..\\outside.z01")]
    [InlineData("../outside.z01")]
    [InlineData("sub\\inner.z01")]
    [InlineData("<absolute>")]
    [InlineData("C:outside.z01")]
    [InlineData("a.zip:hidden")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData(".. ")]
    [InlineData("NUL")]
    [InlineData("")]
    public void GetStreamNeverLeavesTheArchivesFolder(string name)
    {
        using var dir = new TempDir();
        dir.WriteText("outside.z01", "secret");
        dir.WriteText("set\\sub\\inner.z01", "secret");
        using var callback = Callback(dir.WriteText("set\\a.zip", "base"));
        if (name == "<absolute>") name = dir["outside.z01"];

        Assert.Equal(HResult.S_FALSE, callback.GetStream(name, out var stream));
        Assert.Null(stream);
        Assert.Empty(callback.MissingVolumes);
    }

    [Fact]
    public void GetStreamStopsWhenCancelledAndReportsALockedPiece()
    {
        using var dir = new TempDir();
        var basePath = dir.WriteText("a.zip", "base");
        var piece = dir.WriteText("a.z01", "x");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using (var cancelled = Callback(basePath, cts.Token))
            Assert.Equal(HResult.E_ABORT, cancelled.GetStream("a.z01", out _));

        using var locked = new FileStream(piece, FileMode.Open, FileAccess.Read, FileShare.None);
        using var callback = Callback(basePath);
        Assert.Equal(HResult.E_FAIL, callback.GetStream("a.z01", out var stream));
        Assert.Null(stream);
        Assert.IsAssignableFrom<IOException>(callback.VolumeError);
    }

    [Fact]
    public void GetPropertyDescribesTheBaseFile()
    {
        using var dir = new TempDir();
        var basePath = dir.WriteText("설정.part1.rar", "12345");
        using var callback = Callback(basePath);
        var value = default(PropVariant);

        Assert.Equal(HResult.S_OK, callback.GetProperty(ItemPropId.Name, ref value));
        Assert.Equal("설정.part1.rar", value.AsString());
        value.Clear();
        Assert.Equal(HResult.S_OK, callback.GetProperty(ItemPropId.Size, ref value));
        Assert.Equal(5UL, value.AsUInt64());
        Assert.Equal(HResult.S_OK, callback.GetProperty(ItemPropId.IsDir, ref value));
        Assert.False(value.AsBool());
        Assert.Equal(HResult.S_OK, callback.GetProperty(ItemPropId.MTime, ref value));
        Assert.Equal(File.GetLastWriteTimeUtc(basePath), value.AsDateTime());
        Assert.Equal(HResult.S_OK, callback.GetProperty(ItemPropId.CTime, ref value));
        Assert.NotNull(value.AsDateTime());
        Assert.Equal(HResult.S_OK, callback.GetProperty(ItemPropId.Method, ref value));
        Assert.Equal(PropVariant.VT_EMPTY, value.VarType);
    }

    // ---- recognising sets ------------------------------------------------------------------

    private static void Touch(TempDir dir, params string[] names)
    {
        foreach (var n in names) dir.WriteText(n, "x");
    }

    [Theory]
    [InlineData("s.zip", "s.z01,s.z02,s.zip", SplitArchiveKind.ZipVolumes, "s.zip", "")]
    [InlineData("s.z01", "s.z01,s.z02,s.zip", SplitArchiveKind.ZipVolumes, "s.zip", "")]
    [InlineData("s.zip", "s.z01,s.z03,s.zip", SplitArchiveKind.ZipVolumes, "s.zip", "s.z02")]
    [InlineData("s.z01", "s.z01", SplitArchiveKind.ZipVolumes, "s.zip", "s.zip")]
    [InlineData("s.part1.rar", "s.part1.rar,s.part2.rar", SplitArchiveKind.RarParts, "s.part1.rar", "")]
    [InlineData("s.part2.rar", "s.part1.rar,s.part2.rar", SplitArchiveKind.RarParts, "s.part1.rar", "")]
    [InlineData("s.part3.rar", "s.part1.rar,s.part3.rar", SplitArchiveKind.RarParts, "s.part1.rar", "s.part2.rar")]
    [InlineData("s.002", "s.001,s.002", SplitArchiveKind.Numbered, "s.001", "")]
    public void SetsAreRecognised(string opened, string present, SplitArchiveKind kind, string first, string missing)
    {
        using var dir = new TempDir();
        Touch(dir, present.Split(','));

        var info = SplitArchiveSet.Inspect(dir[opened])!;

        Assert.Equal(kind, info.Kind);
        Assert.Equal(dir[first], info.FirstPartPath);
        Assert.Equal(missing, string.Join(",", info.MissingFiles));
        var message = SplitArchiveSet.Describe(info);
        if (missing == "" && opened == first)
        {
            Assert.Null(message);
        }
        else
        {
            Assert.Contains(first, message);
            if (missing != "") Assert.Contains(missing, message);
            var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(dir[opened]));
            Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
            Assert.Equal(message, ex.Message);
        }
    }

    // ---- opening and extracting real sets ----------------------------------------------------

    [Theory]
    [InlineData("zip")]
    [InlineData("rar5")]
    [InlineData("rar4")]
    public void SplitSetOpensListsAndExtractsByteForByte(string format)
    {
        using var dir = new TempDir();
        var files = SampleFiles();
        var pieces = Make(format, dir, files);
        Assert.True(pieces.Count >= 3);
        if (format == "zip")
            Assert.Equal(pieces, SplitArchiveSet.ZipPiecePaths(SplitArchiveSet.Inspect(pieces[^1])!));

        using (var session = ArchiveSession.Open(Base(format, pieces)))
        {
            Assert.Equal(files.Select(f => f.Name).Order(), session.Entries.Where(e => !e.IsDirectory).Select(e => e.Path).Order());
            Assert.Equal(pieces.Sum(p => new FileInfo(p).Length), session.ArchiveBytes);
            Assert.False(session.Test().HasProblems);
            AssertExtracts(session, dir, files);
        }
        AssertNotHeld(pieces);
    }

    [Fact]
    public void ManySmallPiecesAllOpen()
    {
        using var dir = new TempDir();
        var files = SampleFiles();
        var pieces = SplitFixtures.Rar5(dir["set"], files, 1_000);
        Assert.True(pieces.Count > 100);

        // Renamed to the zero-padded names WinRAR writes for a set this big.
        var padded = pieces.Select((p, i) => dir[$"pad.part{i + 1:D3}.rar"]).ToList();
        for (int i = 0; i < pieces.Count; i++) File.Move(pieces[i], padded[i]);

        using (var session = ArchiveSession.Open(padded[0]))
            AssertExtracts(session, dir, files);
        AssertNotHeld(padded);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("rar5")]
    [InlineData("rar4")]
    public void MissingMiddlePieceIsNamed(string format)
    {
        using var dir = new TempDir();
        var pieces = Make(format, dir, SampleFiles());
        File.Delete(pieces[1]);

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(Base(format, pieces)));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains(Path.GetFileName(pieces[1]), ex.Message);
    }

    /// <summary>The names that are left look like a whole set; only 7-Zip notices.</summary>
    [Theory]
    [InlineData("zip")]
    [InlineData("rar5")]
    [InlineData("rar4")]
    public void MissingHighestNumberedPieceIsNamed(string format)
    {
        using var dir = new TempDir();
        var pieces = Make(format, dir, SampleFiles());
        var gone = format == "zip" ? pieces[^2] : pieces[^1];
        File.Delete(gone);
        var left = pieces.Where(File.Exists).ToList();
        Assert.True(SplitArchiveSet.Inspect(Base(format, pieces))!.IsComplete);

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(Base(format, pieces)));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains(Path.GetFileName(gone), ex.Message);
        AssertNotHeld(left); // a failed open lets every piece go
    }

    [Fact]
    public void ZipWithNoVolumeBesideItAsksForTheFirstOne()
    {
        using var dir = new TempDir();
        var pieces = Make("zip", dir, SampleFiles());
        foreach (var p in pieces.SkipLast(1)) File.Delete(p);

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(pieces[^1]));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains("set.z0", ex.Message);
    }

    [Theory]
    [InlineData("zip", "set.zip")]
    [InlineData("rar5", "set.part1.rar")]
    public void OpeningALaterPieceSaysWhichFileToOpen(string format, string expected)
    {
        using var dir = new TempDir();
        var pieces = Make(format, dir, SampleFiles());

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(format == "zip" ? pieces[0] : pieces[1]));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void KoreanCodePageNamesAreReadWhenTheFileListSpansPieces()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var dir = new TempDir();
        var files = Enumerable.Range(1, 40)
            .Select(i => ($"한글 폴더\\보고서 문서 {i:D2}.txt", Encoding.UTF8.GetBytes($"내용 {i}"))).ToList();
        var pieces = SplitFixtures.Zip(dir["옛날.zip"], files, 1_200, Encoding.GetEncoding(949));
        Assert.True(new FileInfo(pieces[^1]).Length < 40 * 46); // the list does not fit in the last piece

        using var session = ArchiveSession.Open(pieces[^1]);

        Assert.Equal(949, session.NameEncoding!.CodePage);
        Assert.Equal(files.Select(f => f.Item1), session.Entries.Select(e => e.Path));
        AssertExtracts(session, dir, files);
    }

    [Fact]
    public void EncryptedSplitZipExtractsWithThePassword()
    {
        using var dir = new TempDir();
        var files = SampleFiles();
        var pieces = SplitFixtures.Zip(dir["set.zip"], files, Piece, password: "pw-1234");

        using var session = ArchiveSession.Open(pieces[^1]);
        Assert.True(session.HasEncryptedEntries);
        var interaction = new FakeInteraction();
        interaction.Passwords.Enqueue("pw-1234");

        AssertExtracts(session, dir, files, interaction);
    }

    [Fact]
    public void OldStyleRarVolumesAlsoOpen()
    {
        using var dir = new TempDir();
        var files = SampleFiles();
        var pieces = SplitFixtures.Rar4(dir["old"], files, Piece, oldNames: true);
        Assert.Equal("old.r00", Path.GetFileName(pieces[1]));

        using (var session = ArchiveSession.Open(pieces[0]))
            AssertExtracts(session, dir, files);

        File.Delete(pieces[1]);
        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(pieces[0]));
        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains("old.r00", ex.Message);
    }

    // ---- ordinary archives are not mistaken for sets ------------------------------------------

    [Theory]
    [InlineData("truncated")]
    [InlineData("garbage")]
    [InlineData("tail-damaged")]
    public void DamagedOrdinaryZipIsNotCalledASplitSet(string damage)
    {
        using var dir = new TempDir();
        var file = dir.WriteFile("src\\data.bin", RandomNumberGenerator.GetBytes(100_000));
        var zip = Compressor.Compress([file], dir["a.zip"], new CompressOptions()).OutputPath;
        var bytes = File.ReadAllBytes(zip);
        if (damage == "truncated") File.WriteAllBytes(zip, bytes[..(bytes.Length / 2)]);
        if (damage == "garbage") File.WriteAllBytes(zip, RandomNumberGenerator.GetBytes(5_000));
        if (damage == "tail-damaged") File.WriteAllBytes(zip, [.. bytes[..^22], .. new byte[22]]);

        try
        {
            using var session = ArchiveSession.Open(zip);
        }
        catch (ArchiveException e)
        {
            Assert.NotEqual(ArchiveErrorKind.SplitArchive, e.Kind);
        }
        AssertNotHeld([zip]);
    }

    [Fact]
    public void OrdinaryZipWithAnUnrelatedZ01BesideItStillOpens()
    {
        using var dir = new TempDir();
        var file = dir.WriteText("src\\a.txt", "hello");
        var zip = Compressor.Compress([file], dir["a.zip"], new CompressOptions()).OutputPath;
        dir.WriteText("a.z01", "left over from something else");

        using var session = ArchiveSession.Open(zip);

        Assert.Equal("a.txt", Assert.Single(session.Entries).Path);
        Assert.Equal(new FileInfo(zip).Length, session.ArchiveBytes); // the stray file is not counted
    }

    /// <summary>".z001" is not what split ZIP tools write; it must end in a message, not a crash.</summary>
    [Fact]
    public void ZipVolumesWithUnusualNumberingFailCleanly()
    {
        using var dir = new TempDir();
        var pieces = Make("zip", dir, SampleFiles());
        for (int i = 0; i < pieces.Count - 1; i++) File.Move(pieces[i], dir[$"set.z{i + 1:D3}"]);

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(pieces[^1]));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
    }

    // ---- file picker and strings ---------------------------------------------------------------

    [Fact]
    public void SplitPiecesAreOfferedAsArchives()
    {
        using var dir = new TempDir();
        foreach (var name in new[] { "a.z01", "a.Z12", "a.z100", "a.zip", "a.part1.rar", "a.001" })
            Assert.True(ArchiveTypes.LooksLikeArchive(dir.WriteText(name, "x")), name);
        foreach (var name in new[] { "a.zoo", "a.z1x", "a.txt" })
            Assert.False(ArchiveTypes.LooksLikeArchive(dir.WriteText(name, "x")), name);

        var patterns = ArchiveTypes.OpenFilter.Split('|')[1].Split(';');
        Assert.Contains("*.z01", patterns);
        Assert.Contains("*.zip", patterns);
        Assert.Contains("*.rar", patterns);
        Assert.Contains("*.001", patterns);
    }

    [Fact]
    public void NewMessagesExistInEveryLanguageWithTheSamePlaceholders()
    {
        var rm = new ResourceManager("DdoddoZip.Core.Resources.CoreStrings", typeof(CoreStrings).Assembly);
        Dictionary<string, string> Load(string culture) => rm
            .GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);

        foreach (var culture in new[] { "", "en", "ja", "zh-Hans", "es" })
        {
            var set = Load(culture);
            foreach (var (key, count) in new[] { ("Core_SplitMissingZip", 3), ("Core_SplitOpenZip", 2), ("Core_SplitVolumeNotFound", 2) })
            {
                Assert.True(set.TryGetValue(key, out var value), $"'{culture}' is missing {key}");
                for (int i = 0; i < count; i++)
                    Assert.Contains($"{{{i}}}", value);
            }
        }
    }
}
