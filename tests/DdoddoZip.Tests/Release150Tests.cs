using System.Collections;
using System.Globalization;
using System.Resources;
using System.Security.Cryptography;
using System.Text.Json;
using DdoddoZip.App.Services;
using DdoddoZip.App.ViewModels;
using DdoddoZip.Core;

namespace DdoddoZip.Tests;

/// <summary>v1.5.0: SHA-256 / MD5 of archive contents, folder-tree drag-out collection, tree toggle setting, new strings.</summary>
public class Release150Tests
{
    private const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
    private const string EmptyMd5 = "d41d8cd98f00b204e9800998ecf8427e";
    private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    private const string AbcMd5 = "900150983cd24fb0d6963f7d28e17f72";

    // ---- FileHashCalculator -----------------------------------------------------------

    [Fact]
    public void EmptyStreamGivesTheKnownEmptyHashes()
    {
        var h = FileHashCalculator.Compute(new MemoryStream());

        Assert.Equal(EmptySha256, h.Sha256);
        Assert.Equal(EmptyMd5, h.Md5);
        Assert.Equal(0, h.Length);
    }

    [Fact]
    public void KnownTestVectorsMatch()
    {
        var h = FileHashCalculator.Compute(new MemoryStream("abc"u8.ToArray()));

        Assert.Equal(AbcSha256, h.Sha256);
        Assert.Equal(AbcMd5, h.Md5);
        Assert.Equal(3, h.Length);
    }

    [Fact]
    public async Task LargeStreamIsHashedAcrossSeveralReads()
    {
        var data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 123); // more than two 1 MB buffers
        var reported = new List<long>();

        var h = await FileHashCalculator.ComputeAsync(new MemoryStream(data), new Progress<long>(reported.Add));

        Assert.Equal(Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), h.Sha256);
        Assert.Equal(Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant(), h.Md5);
        Assert.Equal(data.Length, h.Length);
        await Task.Delay(50); // Progress<T> posts to the thread pool when there is no UI context
        Assert.NotEmpty(reported);
        Assert.Equal(data.Length, reported.Max());
    }

    [Fact]
    public async Task CancelledTokenStopsTheCalculation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => FileHashCalculator.ComputeAsync(new MemoryStream(new byte[10]), null, cts.Token));
    }

    [Theory]
    [InlineData(AbcSha256)]
    [InlineData("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD")]
    [InlineData("  ba7816bf 8f01cfea 414140de 5dae2223 b00361a3 96177a9c b410ff61 f20015ad  ")]
    [InlineData("BA-78-16-BF-8F-01-CF-EA-41-41-40-DE-5D-AE-22-23-B0-03-61-A3-96-17-7A-9C-B4-10-FF-61-F2-00-15-AD")]
    [InlineData("ba:78:16:bf:8f:01:cf:ea:41:41:40:de:5d:ae:22:23:b0:03:61:a3:96:17:7a:9c:b4:10:ff:61:f2:00:15:ad")]
    [InlineData("0xba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("ba7816bf8f01cfea414140de5dae2223\r\nb00361a396177a9cb410ff61f20015ad\r\n")]
    public void CompareIgnoresCaseSpacesAndSeparators(string pasted)
    {
        Assert.True(FileHashCalculator.CompareHex(AbcSha256, pasted));
        Assert.True(FileHashCalculator.CompareHex(pasted, AbcSha256));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ae")] // last digit differs
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015")]  // cut short
    [InlineData(AbcMd5)]                                                           // the other algorithm
    public void CompareRejectsEmptyShortOrDifferentValues(string? pasted)
    {
        Assert.False(FileHashCalculator.CompareHex(AbcSha256, pasted));
    }

    [Fact]
    public void CompareNeverMatchesTwoEmptyValues()
    {
        Assert.False(FileHashCalculator.CompareHex("", ""));
        Assert.False(FileHashCalculator.CompareHex(null, null));
    }

    [Fact]
    public void NormalizeLowercasesAndStripsSeparators()
    {
        Assert.Equal("abcdef12", FileHashCalculator.Normalize(" AB-CD:ef 12 "));
        Assert.Equal("", FileHashCalculator.Normalize(null));
    }

    [Fact]
    public void HashOfAFileFromAnArchiveEqualsHashOfTheOriginal()
    {
        using var dir = new TempDir();
        var bytes = RandomNumberGenerator.GetBytes(200_000);
        var original = dir.WriteFile("src\\data.bin", bytes);
        var archive = dir["a.zip"];
        Compressor.Compress([original], archive, new CompressOptions());

        using var session = ArchiveSession.Open(archive);
        var entry = session.Entries.Single(e => !e.IsDirectory);
        var temp = dir["out"];
        Directory.CreateDirectory(temp);
        session.Extract(new ExtractOptions
        {
            Destination = temp, Indices = [entry.Index], BaseFolder = Path.GetDirectoryName(entry.Path) ?? "",
            FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite,
        });

        using var fs = File.OpenRead(Directory.EnumerateFiles(temp).Single());
        var h = FileHashCalculator.Compute(fs);

        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), h.Sha256);
        Assert.Equal(Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant(), h.Md5);
    }

    // ---- folder tree: what dragging a folder out collects -----------------------------

    private static ArchiveEntry File_(int index, string path, ulong size = 10) =>
        new(index, path, IsDirectory: false, size, size, null, IsEncrypted: false, 0);

    private static ArchiveEntry Dir_(int index, string path) =>
        new(index, path, IsDirectory: true, 0, 0, null, IsEncrypted: false, 0);

    [Fact]
    public void TreeFolderCollectsOnlyItsOwnSubtree()
    {
        var entries = new List<ArchiveEntry>
        {
            File_(0, "readme.txt"),
            Dir_(1, "docs"),
            File_(2, "docs\\a.txt"),
            Dir_(3, "docs\\img"),
            File_(4, "docs\\img\\p.png"),
            File_(5, "docs\\img\\q.png"),
            File_(6, "docsx\\other.txt"),   // looks like a prefix match but is a different folder
            File_(7, "src\\main.cs"),
        };
        var root = FolderNode.Build("test.zip", entries, null);
        var docs = root.Children.Single(c => c.Name == "docs");

        var collected = docs.CollectEntries().Select(e => e.Index).OrderBy(i => i).ToList();

        Assert.Equal([1, 2, 3, 4, 5], collected);
    }

    [Fact]
    public void TreeFolderWithoutItsOwnEntryStillCollectsItsFiles()
    {
        // Many archives list only files; the folder nodes are created on the fly.
        var entries = new List<ArchiveEntry> { File_(0, "a\\b\\x.txt"), File_(1, "a\\b\\c\\y.txt"), File_(2, "a\\z.txt") };
        var root = FolderNode.Build("t.zip", entries, null);
        var b = root.Children.Single().Children.Single();

        Assert.Equal("b", b.Name);
        Assert.Equal("a", b.Parent!.Path);
        Assert.Equal([0, 1], b.CollectEntries().Select(e => e.Index).OrderBy(i => i).ToList());
    }

    [Fact]
    public void EmptyTreeFolderCollectsJustItsOwnEntry()
    {
        var root = FolderNode.Build("t.zip", [Dir_(0, "empty"), File_(1, "f.txt")], null);

        Assert.Equal([0], root.Children.Single().CollectEntries().Select(e => e.Index).ToList());
    }

    [Fact]
    public void RootCollectsEverything()
    {
        var entries = new List<ArchiveEntry> { File_(0, "a.txt"), Dir_(1, "d"), File_(2, "d\\b.txt") };
        var root = FolderNode.Build("t.zip", entries, null);

        Assert.Equal(3, root.CollectEntries().Count);
    }

    // ---- tree show / hide setting -----------------------------------------------------

    [Fact]
    public void FolderTreeIsShownByDefaultAndTheChoiceSurvivesSaving()
    {
        Assert.True(new AppSettings().ShowFolderTree);
        Assert.True(JsonSerializer.Deserialize<AppSettings>("{}")!.ShowFolderTree); // settings files from 1.4

        var hidden = new AppSettings { ShowFolderTree = false };
        var back = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(hidden))!;
        Assert.False(back.ShowFolderTree);
    }

    // ---- strings ----------------------------------------------------------------------

    [Fact]
    public void NewAppStringsExistInEveryLanguage()
    {
        var rm = new ResourceManager("DdoddoZip.App.Resources.Strings", typeof(LocalizationManager).Assembly);
        string[] keys =
        [
            "Main_TreeToggle", "Main_TreeToggleTip", "Main_HashMenu", "Hash_Title", "Hash_Extracting", "Hash_Calculating",
            "Hash_Done", "Hash_Cancelled", "Hash_Failed", "Hash_Recalc", "Hash_Copy", "Hash_Copied", "Hash_CopyFailed",
            "Hash_ExpectedHint", "Hash_WaitCompare", "Hash_Match", "Hash_Mismatch", "Hash_MismatchLength", "Hash_Md5Note",
        ];
        foreach (var culture in new[] { "", "en", "ja", "zh-Hans", "es" })
        {
            var set = rm.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false);
            Assert.NotNull(set);
            var entries = set!.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => e.Value as string);
            foreach (var key in keys)
            {
                Assert.True(entries.TryGetValue(key, out var v), $"'{culture}' is missing {key}");
                Assert.False(string.IsNullOrWhiteSpace(v), $"'{culture}' {key} is empty");
            }
            Assert.Contains("{0}", entries["Hash_MismatchLength"]);
            Assert.Contains("{1}", entries["Hash_MismatchLength"]);
        }
    }

    [Fact]
    public void EveryLanguageHasExactlyTheNeutralKeys()
    {
        var rm = new ResourceManager("DdoddoZip.App.Resources.Strings", typeof(LocalizationManager).Assembly);
        var neutral = rm.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
        foreach (var culture in new[] { "en", "ja", "zh-Hans", "es" })
        {
            var keys = rm.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!
                .Cast<DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
            Assert.Empty(neutral.Except(keys));
            Assert.Empty(keys.Except(neutral));
        }
    }
}
