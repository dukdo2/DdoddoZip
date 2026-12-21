using System.Collections;
using System.Globalization;
using System.Resources;
using System.Security.Cryptography;
using DdoddoZip.App.Services;
using DdoddoZip.App.Views;
using DdoddoZip.Core;

namespace DdoddoZip.Tests;

/// <summary>v1.6.0: making split archives ("x.zip.001"...), opening them again, new strings.</summary>
public class Release160Tests
{
    private const long Piece = VolumeSplitter.MinVolumeSize;

    /// <summary>Text, a Korean name, a subfolder and random data that does not shrink (several pieces).</summary>
    private static string MakeSource(TempDir dir)
    {
        var root = SampleData.CreateSampleTree(dir);
        dir.WriteFile("자료\\큰 파일.bin", RandomNumberGenerator.GetBytes(200_000));
        return root;
    }

    private static CompressResult Split(string source, string destination, ArchiveKind kind, long? size = Piece,
        string? password = null, bool hideNames = false, CompressLevel level = CompressLevel.Normal) =>
        Compressor.Compress([source], destination, new CompressOptions
        {
            Kind = kind, SplitSizeBytes = size, Password = password, EncryptFileNames = hideNames, Level = level,
        });

    private static void AssertExtractsBack(TempDir dir, string firstPiece, string source, string? password = null)
    {
        var output = dir["out-" + Guid.NewGuid().ToString("N")[..6]];
        using (var session = ArchiveSession.Open(firstPiece, new ArchiveOpenOptions { Password = password }))
        {
            var result = session.Extract(new ExtractOptions
            {
                Destination = output, FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite,
            });
            Assert.False(result.HasProblems);
        }
        Assert.Equal(SampleData.Snapshot(source), SampleData.Snapshot(Path.Combine(output, Path.GetFileName(source))));
    }

    private static string[] FilesIn(string folder) =>
        Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();

    // ---- round trip ------------------------------------------------------------------

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.SevenZip)]
    [InlineData(ArchiveKind.Tar)]
    [InlineData(ArchiveKind.TarGz)]
    public void SplitArchiveOpensFromItsFirstPieceAndExtractsByteForByte(ArchiveKind kind)
    {
        using var dir = new TempDir();
        var source = MakeSource(dir);
        var dest = dir["나눔" + ArchiveKindInfo.Extension(kind)];

        var result = Split(source, dest, kind);

        Assert.True(result.VolumePaths.Count >= 3);
        Assert.Equal(dest + ".001", result.OutputPath);
        Assert.Equal(Enumerable.Range(1, result.VolumePaths.Count).Select(i => VolumeSplitter.VolumePath(dest, i)), result.VolumePaths);
        Assert.False(File.Exists(dest));
        var sizes = result.VolumePaths.Select(p => new FileInfo(p).Length).ToList();
        Assert.All(sizes.SkipLast(1), s => Assert.Equal(Piece, s));
        Assert.InRange(sizes[^1], 1, Piece);
        Assert.Equal(result.ArchiveBytes, sizes.Sum());
        Assert.Empty(Directory.GetFiles(dir.Path, "*.ddz-tmp"));

        var info = SplitArchiveSet.Inspect(result.OutputPath)!;
        Assert.Equal(SplitArchiveKind.Numbered, info.Kind);
        Assert.True(info.IsComplete);
        Assert.True(info.OpenedIsFirstPart);
        Assert.Equal(sizes.Count, info.PartCount);

        using (var session = ArchiveSession.Open(result.OutputPath))
        {
            Assert.Equal(result.ArchiveBytes, session.ArchiveBytes);
            Assert.Equal(result.OutputPath, session.ArchivePath);
            Assert.Contains(session.Entries, e => e.Path == "자료\\한글 문서.txt");
            Assert.False(session.Test().HasProblems);
        }
        AssertExtractsBack(dir, result.OutputPath, source);
    }

    [Theory]
    [InlineData(ArchiveKind.Zip, false)]
    [InlineData(ArchiveKind.SevenZip, false)]
    [InlineData(ArchiveKind.SevenZip, true)]
    public void EncryptedSplitArchiveRoundTrips(ArchiveKind kind, bool hideNames)
    {
        using var dir = new TempDir();
        var source = MakeSource(dir);

        var result = Split(source, dir["s" + ArchiveKindInfo.Extension(kind)], kind, password: "pw-1234", hideNames: hideNames);

        Assert.NotEmpty(result.VolumePaths);
        AssertExtractsBack(dir, result.OutputPath, source, "pw-1234");
    }

    [Fact]
    public void ExtractIntoNamedFolderDropsBothExtensions()
    {
        using var dir = new TempDir();
        var a = dir.WriteFile("src\\a.bin", RandomNumberGenerator.GetBytes(100_000));
        var b = dir.WriteFile("src\\b.bin", RandomNumberGenerator.GetBytes(100_000));
        var result = Compressor.Compress([a, b], dir["묶음.zip"], new CompressOptions { SplitSizeBytes = Piece });

        using var session = ArchiveSession.Open(result.OutputPath);
        var extracted = session.Extract(new ExtractOptions { Destination = dir["out"], FolderMode = FolderMode.Always });

        Assert.Equal(Path.Combine(dir["out"], "묶음"), extracted.OutputDirectory);
    }

    [Theory]
    [InlineData("a.zip.001", "a")]
    [InlineData("a.7z.001", "a")]
    [InlineData("a.tar.gz.001", "a")]
    [InlineData("사진.001", "사진")]
    [InlineData("v1.5.001", "v1.5")]
    public void BaseNameOfAFirstPiece(string fileName, string expected) =>
        Assert.Equal(expected, NamePolicy.ArchiveBaseName(fileName));

    [Theory]
    [InlineData("a.tar.gz.001", true)]
    [InlineData("a.tgz", true)]
    [InlineData("a.zip.001", false)]
    public void SplitCompoundTarIsRecognisedForTheProgressWindow(string fileName, bool expected) =>
        Assert.Equal(expected, ArchiveSession.IsCompoundTar(fileName));

    // ---- size boundaries -------------------------------------------------------------

    [Fact]
    public void ArchiveThatFitsInOnePieceStaysASingleFile()
    {
        using var dir = new TempDir();
        var file = dir.WriteFile("src\\data.bin", RandomNumberGenerator.GetBytes(100_000));
        var plain = Compressor.Compress([file], dir["plain.zip"], new CompressOptions { Level = CompressLevel.Store });

        // exactly the archive's size: still one file
        var exact = Compressor.Compress([file], dir["exact.zip"],
            new CompressOptions { Level = CompressLevel.Store, SplitSizeBytes = plain.ArchiveBytes });

        Assert.Empty(exact.VolumePaths);
        Assert.Equal(dir["exact.zip"], exact.OutputPath);
        Assert.Equal(plain.ArchiveBytes, new FileInfo(exact.OutputPath).Length);
        Assert.False(File.Exists(dir["exact.zip.001"]));

        // one byte less: two pieces, the second holding that one byte
        var over = Compressor.Compress([file], dir["over.zip"],
            new CompressOptions { Level = CompressLevel.Store, SplitSizeBytes = plain.ArchiveBytes - 1 });

        Assert.Equal(2, over.VolumePaths.Count);
        Assert.Equal(1, new FileInfo(over.VolumePaths[1]).Length);
        Assert.False(File.Exists(dir["over.zip"]));
    }

    [Fact]
    public void WithoutASplitSizeTheOutputIsOneFile()
    {
        using var dir = new TempDir();
        var source = MakeSource(dir);

        var result = Split(source, dir["one.zip"], ArchiveKind.Zip, size: null);

        Assert.Empty(result.VolumePaths);
        Assert.Equal(dir["one.zip"], result.OutputPath);
        Assert.True(result.ArchiveBytes > Piece);
        Assert.Equal(["one.zip"], FilesIn(dir.Path));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(VolumeSplitter.MinVolumeSize - 1)]
    public void TooSmallAPieceSizeIsRefusedAndNothingIsWritten(long size)
    {
        using var dir = new TempDir();
        var file = dir.WriteFile("src\\data.bin", new byte[10]);

        var ex = Assert.Throws<ArchiveException>(() => Split(file, dir["a.zip"], ArchiveKind.Zip, size));

        Assert.Equal(ArchiveErrorKind.Unsupported, ex.Kind);
        Assert.Empty(FilesIn(dir.Path));
    }

    [Fact]
    public void MoreThan999PiecesIsRefusedAndNothingIsLeft()
    {
        using var dir = new TempDir();
        var file = dir["big.bin"];
        using (var fs = File.Create(file)) fs.SetLength(Piece * VolumeSplitter.MaxVolumes + 1);

        var ex = Assert.Throws<ArchiveException>(() => VolumeSplitter.Split(file, dir["a.zip"], Piece));

        Assert.Equal(ArchiveErrorKind.Unsupported, ex.Kind);
        Assert.Equal(["big.bin"], FilesIn(dir.Path));
    }

    // ---- older files, cancel, failure --------------------------------------------------

    [Fact]
    public void PiecesLeftFromAnOlderSetAreReplaced()
    {
        using var dir = new TempDir();
        var source = MakeSource(dir);
        for (int i = 1; i <= 30; i++) dir.WriteText($"a.zip.{i:D3}", "old");
        dir.WriteText("a.zip.000", "not a piece");
        dir.WriteText("a.zip.bak", "keep");

        var result = Split(source, dir["a.zip"], ArchiveKind.Zip);

        Assert.Equal(result.VolumePaths, VolumeSplitter.ExistingVolumes(dir["a.zip"]));
        Assert.True(File.Exists(dir["a.zip.000"]));
        Assert.True(File.Exists(dir["a.zip.bak"]));
        AssertExtractsBack(dir, result.OutputPath, source);
    }

    [Fact]
    public void OldPiecesInsideTheSourceFolderAreNotPackedIntoTheNewSet()
    {
        using var dir = new TempDir();
        var source = MakeSource(dir);
        dir.WriteText("자료\\self.zip.001", "old piece");

        var result = Split(source, dir["자료\\self.zip"], ArchiveKind.Zip);

        using var session = ArchiveSession.Open(result.OutputPath);
        Assert.DoesNotContain(session.Entries, e => e.Name.StartsWith("self.zip", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs the callback on the reporting thread, so cancelling happens mid-job.</summary>
    private sealed class OnReport(Action<ArchiveProgress> action) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => action(value);
    }

    [Fact]
    public void CancellingWhilePiecesAreWrittenKeepsTheOldSetAndLeavesNoTempFile()
    {
        using var dir = new TempDir();
        var data = dir.WriteFile("data.bin", RandomNumberGenerator.GetBytes(300_000));
        dir.WriteText("a.zip.001", "old one");
        dir.WriteText("a.zip.002", "old two");
        using var cts = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            VolumeSplitter.Split(data, dir["a.zip"], Piece, new OnReport(_ => cts.Cancel()), cts.Token));

        Assert.Equal(["a.zip.001", "a.zip.002", "data.bin"], FilesIn(dir.Path));
        Assert.Equal("old one", File.ReadAllText(dir["a.zip.001"]));
    }

    [Fact]
    public void CancelledCompressionLeavesNothingBehind()
    {
        using var dir = new TempDir();
        var file = dir.WriteFile("src\\data.bin", RandomNumberGenerator.GetBytes(300_000));
        var output = dir["out"];
        Directory.CreateDirectory(output);
        using var cts = new CancellationTokenSource();
        var cancelAtFirstPiece = new OnReport(p =>
        {
            if (p.CurrentItem?.EndsWith(".001", StringComparison.Ordinal) == true) cts.Cancel();
        });

        Assert.ThrowsAny<OperationCanceledException>(() => Compressor.Compress(
            [file], Path.Combine(output, "a.zip"), new CompressOptions { SplitSizeBytes = Piece }, cancelAtFirstPiece, cts.Token));

        Assert.Empty(FilesIn(output));
    }

    [Fact]
    public void FailingToNameAPiecePutsTheOldSetBack()
    {
        using var dir = new TempDir();
        var data = dir.WriteFile("data.bin", RandomNumberGenerator.GetBytes(300_000));
        dir.WriteText("a.zip.001", "old one");
        Directory.CreateDirectory(dir["a.zip.002"]); // a folder where the second piece should go

        var ex = Assert.Throws<ArchiveException>(() => VolumeSplitter.Split(data, dir["a.zip"], Piece));

        Assert.Equal(ArchiveErrorKind.Io, ex.Kind);
        Assert.Equal("old one", File.ReadAllText(dir["a.zip.001"]));
        Assert.Equal(["a.zip.001", "data.bin"], FilesIn(dir.Path));
    }

    // ---- opening incomplete sets -------------------------------------------------------

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.SevenZip)]
    public void MissingMiddlePieceIsNamed(ArchiveKind kind)
    {
        using var dir = new TempDir();
        var result = Split(MakeSource(dir), dir["a" + ArchiveKindInfo.Extension(kind)], kind);
        File.Delete(result.VolumePaths[1]);

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(result.OutputPath));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains(Path.GetFileName(result.VolumePaths[1]), ex.Message);
    }

    [Fact]
    public void MissingLastPieceOfA7zIsReportedAsASplitProblem()
    {
        using var dir = new TempDir();
        var result = Split(MakeSource(dir), dir["a.7z"], ArchiveKind.SevenZip);
        File.Delete(result.VolumePaths[^1]); // the names that are left look like a whole set

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(result.OutputPath));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
    }

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.SevenZip)]
    [InlineData(ArchiveKind.Tar)]
    [InlineData(ArchiveKind.TarGz)]
    public void MissingLastPieceNeverPassesAsAGoodArchive(ArchiveKind kind)
    {
        using var dir = new TempDir();
        var result = Split(MakeSource(dir), dir["a" + ArchiveKindInfo.Extension(kind)], kind);
        File.Delete(result.VolumePaths[^1]);

        bool reported;
        try
        {
            using var session = ArchiveSession.Open(result.OutputPath);
            reported = session.Test().HasProblems;
        }
        catch (ArchiveException)
        {
            reported = true;
        }

        Assert.True(reported);
    }

    // ---- compress window and strings ---------------------------------------------------

    [Theory]
    [InlineData("1", 1L << 20)]
    [InlineData(" 25 ", 25L << 20)]
    [InlineData("1048576", 1L << 40)]
    public void TypedSizeIsReadAsMegabytes(string text, long bytes)
    {
        Assert.True(CompressWindow.TryParseSplitMegabytes(text, out var parsed));
        Assert.Equal(bytes, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("1,000")]
    [InlineData("10MB")]
    [InlineData("1048577")]
    [InlineData("99999999999999999999")]
    public void OtherTypedValuesAreRejected(string? text) =>
        Assert.False(CompressWindow.TryParseSplitMegabytes(text, out _));

    [Theory]
    [InlineData("DdoddoZip.App.Resources.Strings", false, new[]
    {
        "Comp_SplitLabel", "Comp_SplitNone", "Comp_SplitEmail", "Comp_SplitCustom", "Comp_SplitHint",
        "Comp_SplitInvalid", "Comp_SplitOverwriteVolumes", "Comp_SplitOverwriteSingle",
    })]
    [InlineData("DdoddoZip.Core.Resources.CoreStrings", true, new[]
    {
        "Core_SplitTooSmall", "Core_SplitTooMany", "Core_SplitUnreadable",
    })]
    public void NewStringsExistInEveryLanguageWithTheSamePlaceholders(string name, bool core, string[] keys)
    {
        var assembly = core ? typeof(VolumeSplitter).Assembly : typeof(LocalizationManager).Assembly;
        var rm = new ResourceManager(name, assembly);
        Dictionary<string, string> Load(string culture) => rm
            .GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        static string[] Placeholders(string value) =>
            System.Text.RegularExpressions.Regex.Matches(value, @"\{\d+\}").Select(m => m.Value).Distinct().Order().ToArray();

        var neutral = Load("");
        foreach (var culture in new[] { "en", "ja", "zh-Hans", "es" })
        {
            var set = Load(culture);
            Assert.Empty(neutral.Keys.Except(set.Keys));
            Assert.Empty(set.Keys.Except(neutral.Keys));
            foreach (var key in keys)
            {
                Assert.False(string.IsNullOrWhiteSpace(set[key]), $"'{culture}' {key} is empty");
                Assert.Equal(Placeholders(neutral[key]), Placeholders(set[key]));
            }
        }
    }
}
