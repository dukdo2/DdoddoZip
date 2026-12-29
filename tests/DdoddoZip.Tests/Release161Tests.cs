using System.Runtime.InteropServices;
using DdoddoZip.App.Services;
using DdoddoZip.App.ViewModels;
using DdoddoZip.Core;
using DdoddoZip.Core.Interop;

namespace DdoddoZip.Tests;

/// <summary>v1.6.1: pre-summed folder sizes, managed natural sort, stream release when compressing fails.</summary>
public class Release161Tests
{
    private static ArchiveEntry File_(int index, string path, ulong size) =>
        new(index, path, false, size, size / 2, null, false, 0);

    private static ArchiveEntry Dir(int index, string path) =>
        new(index, path, true, 0, 0, null, false, 0);

    // ---- folder totals ------------------------------------------------------------------

    [Fact]
    public void FolderTotalsMatchWalkingTheSubtree()
    {
        var entries = new List<ArchiveEntry>
        {
            File_(0, "root.txt", 5),
            Dir(1, "a"),
            File_(2, "a\\one.bin", 100),
            File_(3, "a\\b\\two.bin", 2_000),
            File_(4, "a\\b\\c\\three.bin", 30_000),
            File_(5, "z\\other.bin", 7),          // folder "z" has no entry of its own
            Dir(6, "empty"),
        };
        var root = FolderNode.Build("test", entries, null);

        foreach (var node in root.SelfAndDescendants())
        {
            var walked = node.CollectEntries();
            Assert.Equal((ulong)walked.Sum(e => (long)e.Size), node.TotalSize);
            Assert.Equal(walked.Count(e => !e.IsDirectory), node.TotalFileCount);
        }
        Assert.Equal(32_112UL, root.TotalSize);
        Assert.Equal(5, root.TotalFileCount);

        var a = root.Children.Single(c => c.Name == "a");
        Assert.Equal(32_100UL, a.TotalSize);
        Assert.Equal(3, a.TotalFileCount);
        Assert.Equal(0UL, root.Children.Single(c => c.Name == "empty").TotalSize);
    }

    // ---- natural sort -------------------------------------------------------------------

    [Fact]
    public void NaturalComparerOrdersNumbersByValueAndIgnoresCase()
    {
        var names = new[] { "file10.txt", "File2.txt", "file1.txt", "file02.txt", "FILE20.txt", "a.txt", "B.txt", "가.txt", "나2.txt", "나10.txt" };
        var sorted = names.Order(Comparer<string>.Create(NaturalComparer.Compare)).ToArray();
        Assert.Equal(["a.txt", "B.txt", "file1.txt", "File2.txt", "file02.txt", "file10.txt", "FILE20.txt", "가.txt", "나2.txt", "나10.txt"], sorted);

        Assert.Equal(0, NaturalComparer.Compare("Abc", "aBC"));
        Assert.True(NaturalComparer.Compare("a9", "a10") < 0);
        Assert.True(NaturalComparer.Compare("a", "a1") < 0);
        Assert.True(NaturalComparer.Compare("x", null) > 0);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    [Fact]
    public void NaturalComparerAgreesWithExplorerOrderOnTypicalNames()
    {
        string[] names =
        [
            "photo1.jpg", "photo2.jpg", "photo10.jpg", "Photo11.JPG", "report 2024.docx", "report 2025.docx",
            "readme.txt", "Readme2.txt", "가나다.txt", "가나라.txt", "사진 1.png", "사진 12.png", "사진 3.png",
            "chapter9", "chapter10", "chapter100", "Zeta", "alpha",
        ];
        foreach (var a in names)
            foreach (var b in names)
                Assert.Equal(Math.Sign(StrCmpLogicalW(a, b)), Math.Sign(NaturalComparer.Compare(a, b)));
    }

    // ---- stream release -----------------------------------------------------------------

    private static UpdateCallback MakeCallback(string path, out UpdateItem item)
    {
        item = new UpdateItem(path, "data.bin", false, (ulong)new FileInfo(path).Length, FileAttributes.Normal,
            DateTime.UtcNow, DateTime.UtcNow, DateTime.UtcNow);
        return new UpdateCallback([item], null, null, CancellationToken.None);
    }

    [Fact]
    public void CompleteReleasesEverySourceFileHandle()
    {
        using var dir = new TempDir();
        var path = dir.WriteFile("data.bin", new byte[1000]);
        var callback = MakeCallback(path, out _);

        Assert.Equal(HResult.S_OK, callback.GetStream(0, out var stream));
        Assert.NotNull(stream);
        Assert.Equal(1, callback.OpenStreamCount);
        // Still open: an exclusive open must fail while the engine could be reading.
        Assert.Throws<IOException>(() => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());

        callback.Complete();

        Assert.Equal(0, callback.OpenStreamCount);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        callback.Complete(); // calling it again (normal path, then finally) is harmless
    }

    [Fact]
    public void SetOperationResultKeepsStreamsOpenForOtherWorkerThreads()
    {
        using var dir = new TempDir();
        var path = dir.WriteFile("data.bin", new byte[1000]);
        var callback = MakeCallback(path, out _);
        callback.GetStream(0, out _);

        // Finishing one item must not close handles that parallel (ZIP) workers may still read or re-read.
        Assert.Equal(HResult.S_OK, callback.SetOperationResult(OperationResult.Ok));
        Assert.Equal(1, callback.OpenStreamCount);
        callback.Complete();
        Assert.Equal(0, callback.OpenStreamCount);
    }

    [Fact]
    public void CancelledCompressionLeavesSourceFilesUnlocked()
    {
        using var dir = new TempDir();
        var source = dir.WriteFile("big\\data.bin", System.Security.Cryptography.RandomNumberGenerator.GetBytes(3_000_000));
        using var cts = new CancellationTokenSource();
        var progress = new Progress<ArchiveProgress>(_ => cts.Cancel());

        try
        {
            Compressor.Compress([dir["big"]], dir["out.zip"], new CompressOptions { Kind = ArchiveKind.Zip }, progress, cts.Token);
        }
        catch (OperationCanceledException) { }

        using var exclusive = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.False(File.Exists(dir["out.zip"]));
    }
}
