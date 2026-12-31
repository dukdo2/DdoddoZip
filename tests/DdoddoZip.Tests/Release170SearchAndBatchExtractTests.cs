using System.Collections;
using System.Globalization;
using System.Resources;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DdoddoZip.App.Services;
using DdoddoZip.App.ViewModels;
using DdoddoZip.Core;

namespace DdoddoZip.Tests;

/// <summary>v1.7.0: search inside an archive (Ctrl+F) and extracting several archives in one go.</summary>
public class Release170SearchAndBatchExtractTests
{
    // ───────────────────────── search ─────────────────────────

    private static ArchiveEntry File_(int index, string path) => new(index, path, false, 10, 5, null, false, 0);

    private static FolderNode Tree() => FolderNode.Build("sample.zip",
    [
        new ArchiveEntry(0, "Docs", true, 0, 0, null, false, 0),
        File_(1, "Docs\\Report.PDF"),
        File_(2, "Docs\\2026\\report final.txt"),
        File_(3, "photo.png"),
        File_(4, "images\\logo.PNG"),        // "images" has no entry of its own
        File_(5, "images\\png-guide.md"),
        File_(6, "pdf\\readme"),
    ], null);

    private static List<string> Names(IEnumerable<SearchHit> hits) =>
        hits.Select(h => h.Folder?.Path ?? h.Entry!.Path).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public void SearchFindsPartOfANameIgnoringCaseAcrossAllFolders()
    {
        var hits = ArchiveSearch.Find(Tree(), "  REPORT ");

        Assert.Equal(["Docs\\2026\\report final.txt", "Docs\\Report.PDF"], Names(hits));
        Assert.Equal(2, hits.Count);
        Assert.Equal("Docs", hits.Single(h => h.Entry!.Index == 1).Location);
        Assert.Equal("Docs\\2026", hits.Single(h => h.Entry!.Index == 2).Location);
    }

    [Fact]
    public void SearchMatchesFoldersByNameAndNeverTheRoot()
    {
        var hits = ArchiveSearch.Find(Tree(), "pdf");

        Assert.Equal(["Docs\\Report.PDF", "pdf"], Names(hits));
        Assert.Equal("", hits.Single(h => h.Folder is not null).Location);
        Assert.Empty(ArchiveSearch.Find(Tree(), "sample"));
    }

    [Fact]
    public void WildcardMustFitTheWholeName()
    {
        Assert.Equal(["images\\logo.PNG", "photo.png"], Names(ArchiveSearch.Find(Tree(), "*.png"))); // not "png-guide.md"
        Assert.Equal(["Docs\\Report.PDF"], Names(ArchiveSearch.Find(Tree(), "*.pdf")));              // not the folder "pdf"
        Assert.Equal(["photo.png"], Names(ArchiveSearch.Find(Tree(), "phot?.*")));
        Assert.Empty(ArchiveSearch.Find(Tree(), "*.exe"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("없는 이름")]
    public void SearchWithNothingToFindIsEmpty(string query) => Assert.Empty(ArchiveSearch.Find(Tree(), query));

    [Fact]
    public void KoreanNamesStoredDecomposedAreFoundByTypedText()
    {
        var decomposed = "보고서.hwp".Normalize(NormalizationForm.FormD); // what macOS puts into a ZIP
        var root = FolderNode.Build("mac.zip", [File_(0, decomposed)], null);

        Assert.Single(ArchiveSearch.Find(root, "보고"));
        Assert.Single(ArchiveSearch.Find(root, "보고서.*"));
    }

    [Fact]
    public void ResultsAreExtractedFromTheDeepestFolderTheyShare()
    {
        Assert.Equal("a\\b", ArchiveSearch.CommonBaseFolder(["a\\b\\c.txt"]));
        Assert.Equal("a", ArchiveSearch.CommonBaseFolder(["a\\b\\c.txt", "A\\d.txt"]));
        Assert.Equal("", ArchiveSearch.CommonBaseFolder(["a\\b\\c.txt", "d.txt"]));
        Assert.Equal("", ArchiveSearch.CommonBaseFolder(["ab\\x", "a\\x"])); // whole folder names only
        Assert.Equal("", ArchiveSearch.CommonBaseFolder([]));
    }

    [Fact]
    public void SearchResultsFromDifferentFoldersExtractWithoutColliding()
    {
        using var dir = new TempDir();
        dir.WriteText("src\\one\\same.txt", "first");
        dir.WriteText("src\\two\\same.txt", "second");
        var zip = Compress(dir, "s.zip", dir["src"]);

        using var session = ArchiveSession.Open(zip);
        var hits = ArchiveSearch.Find(FolderNode.Build("s.zip", session.Entries, null), "same");
        Assert.Equal(2, hits.Count);

        var result = session.Extract(new ExtractOptions
        {
            Destination = dir["out"], FolderMode = FolderMode.Never, Overwrite = OverwriteMode.Overwrite,
            Indices = hits.Select(h => h.Entry!.Index).ToList(),
            BaseFolder = ArchiveSearch.CommonBaseFolder(hits.Select(h => h.Entry!.Path)),
        });

        Assert.Equal(2, result.FilesWritten);
        Assert.Equal("first", File.ReadAllText(dir["out\\one\\same.txt"]));
        Assert.Equal("second", File.ReadAllText(dir["out\\two\\same.txt"]));
    }

    // ───────────────────────── grouping ─────────────────────────

    private static List<string> Touch(TempDir dir, params string[] names) => names.Select(n => dir.WriteText(n, "x")).ToList();

    private static List<string> Group(IEnumerable<string> paths) => BatchExtract.Group(paths).Select(Path.GetFileName).ToList()!;

    [Fact]
    public void PiecesOfOneSplitSetCountAsOneArchive()
    {
        using var dir = new TempDir();
        var files = Touch(dir, "a.zip", "c.z01", "c.z02", "c.zip", "d.7z.002", "d.7z.001", "e.part2.rar", "e.part1.rar",
            "old.r00", "old.rar", "old.r01");

        Assert.Equal(["a.zip", "c.zip", "d.7z.001", "e.part1.rar", "old.rar"], Group(files));
        Assert.All(files, f => Assert.True(BatchExtract.IsArchiveOrPiece(f), f));
    }

    [Fact]
    public void UnpaddedRarSetWithTenPartsStaysOneSet()
    {
        using var dir = new TempDir();
        var files = Touch(dir, [.. Enumerable.Range(1, 11).Reverse().Select(i => $"v.part{i}.rar")]);

        Assert.Equal(["v.part1.rar"], Group(files));
    }

    [Fact]
    public void SameFileTwiceIsExtractedOnce()
    {
        using var dir = new TempDir();
        var files = Touch(dir, "a.zip");

        Assert.Equal(["a.zip"], Group([files[0], files[0].ToUpperInvariant()]), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void OrdinaryFilesAreNotTakenForArchives()
    {
        using var dir = new TempDir();
        var files = Touch(dir, "note.txt", "lonely.002", "data.r00");

        Assert.All(files, f => Assert.False(BatchExtract.IsArchiveOrPiece(f), f));
        Assert.False(BatchExtract.IsArchiveOrPiece(dir.Path));       // a folder
        Assert.False(BatchExtract.IsArchiveOrPiece(dir["gone.zip"]));
    }

    [Fact]
    public void SetWithoutItsFirstPieceKeepsAGivenPieceSoOpeningItExplains()
    {
        using var dir = new TempDir();
        var files = Touch(dir, "m.z01", "m.z02"); // no "m.zip"

        var group = BatchExtract.Group(files);
        Assert.Equal([files[0]], group);

        var result = BatchExtract.Run(group, Each(dir["out"]));
        Assert.Equal(0, result.Succeeded);
        Assert.Contains("m.zip", Assert.Single(result.Failures).Reason);
    }

    // ───────────────────────── batch extraction ─────────────────────────

    private static string Compress(TempDir dir, string name, string source, string? password = null)
    {
        var path = dir[name];
        Compressor.Compress([source], path, new CompressOptions
        {
            Kind = name.EndsWith(".7z", StringComparison.Ordinal) ? ArchiveKind.SevenZip : ArchiveKind.Zip,
            Password = password,
        });
        return path;
    }

    private static BatchExtractSettings Each(string? destination, OverwriteMode overwrite = OverwriteMode.Overwrite) =>
        new(destination, FolderMode.Always, overwrite);

    private sealed class Recorder : IProgress<BatchProgress>
    {
        public List<BatchProgress> Seen { get; } = [];
        public void Report(BatchProgress value) => Seen.Add(value);
    }

    [Fact]
    public void BrokenArchiveDoesNotStopTheOthersAndIsSummarized()
    {
        using var dir = new TempDir();
        var first = Compress(dir, "first.zip", dir.WriteText("one.txt", "one"));
        var broken = dir.WriteFile("broken.zip", RandomNumberGenerator.GetBytes(20_000));
        var data = RandomNumberGenerator.GetBytes(100_000);
        var pieces = SplitFixtures.Zip(dir["split.zip"], [("big.bin", data)], 40_000);
        Assert.True(pieces.Count >= 3);

        // Dropped in any order, every piece of the split set included.
        var group = BatchExtract.Group([first, broken, .. pieces]);
        Assert.Equal([first, broken, dir["split.zip"]], group);

        var progress = new Recorder();
        var result = BatchExtract.Run(group, Each(dir["out"]), progress: progress);

        Assert.Equal(2, result.Succeeded);
        Assert.Equal(broken, Assert.Single(result.Failures).ArchivePath);
        Assert.False(string.IsNullOrWhiteSpace(result.Failures[0].Reason));
        Assert.Equal("one", File.ReadAllText(dir["out\\first\\one.txt"]));
        Assert.Equal(data, File.ReadAllBytes(dir["out\\split\\big.bin"]));

        Assert.Equal([1, 2, 3], progress.Seen.Select(p => p.Index).Distinct());
        Assert.All(progress.Seen, p => Assert.Equal(3, p.Count));
        var bytes = progress.Seen.Select(p => p.CompletedBytes).ToList();
        Assert.Equal(bytes.Order(), bytes); // the overall bar never goes back
        Assert.All(progress.Seen, p => Assert.True(p.CompletedBytes <= p.TotalBytes));
    }

    [Fact]
    public void WithoutADestinationEachArchiveExtractsNextToItself()
    {
        using var dir = new TempDir();
        var source = dir.WriteText("in.txt", "text");
        Directory.CreateDirectory(dir["x"]);
        Directory.CreateDirectory(dir["y"]);
        var a = Compress(dir, "x\\a.zip", source);
        var b = Compress(dir, "y\\b.7z", source);

        var result = BatchExtract.Run([a, b], new(null, FolderMode.Never, OverwriteMode.Overwrite));

        Assert.Equal(2, result.Succeeded);
        Assert.True(File.Exists(dir["x\\in.txt"]));
        Assert.True(File.Exists(dir["y\\in.txt"]));
    }

    [Theory]
    [InlineData("locked.zip")] // the password is asked while extracting
    [InlineData("locked.7z")]
    public void DeclinedPasswordFailsThatArchiveOnly(string name)
    {
        using var dir = new TempDir();
        var source = dir.WriteText("secret.txt", "secret");
        var locked = Compress(dir, name, source, password: "pw");
        var open = Compress(dir, "open.zip", source);
        var interaction = new FakeInteraction(); // answers "cancel"

        var result = BatchExtract.Run([locked, open], Each(dir["out"]), interaction);

        Assert.True(interaction.PasswordQuestions > 0);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(locked, Assert.Single(result.Failures).ArchivePath);
        Assert.True(File.Exists(dir["out\\open\\secret.txt"]));
    }

    [Fact]
    public void DeclinedPasswordWhileOpeningHiddenNamesFailsThatArchiveOnly()
    {
        using var dir = new TempDir();
        var source = dir.WriteText("secret.txt", "secret");
        Compressor.Compress([source], dir["hidden.7z"], new CompressOptions
        {
            Kind = ArchiveKind.SevenZip, Password = "pw", EncryptFileNames = true,
        });
        var open = Compress(dir, "open.zip", source);

        var result = BatchExtract.Run([dir["hidden.7z"], open], Each(dir["out"]), new FakeInteraction());

        Assert.Equal(1, result.Succeeded);
        Assert.Equal(dir["hidden.7z"], Assert.Single(result.Failures).ArchivePath);
    }

    [Fact]
    public void WrongPasswordThenGivingUpFailsThatArchiveOnly()
    {
        using var dir = new TempDir();
        var source = dir.WriteText("secret.txt", "secret");
        var locked = Compress(dir, "locked.zip", source, password: "pw");
        var open = Compress(dir, "open.zip", source);
        var interaction = new FakeInteraction();
        interaction.Passwords.Enqueue("nope");

        var result = BatchExtract.Run([locked, open], Each(dir["out"]), interaction);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal(locked, Assert.Single(result.Failures).ArchivePath);
    }

    private sealed class CountingOverwrite(OverwriteDecision decision) : IArchiveInteraction
    {
        public int Questions { get; private set; }
        public string? AskPassword(string archivePath, bool previousWasWrong) => null;
        public OverwriteDecision AskOverwrite(OverwriteRequest request)
        {
            Questions++;
            return decision;
        }
    }

    [Fact]
    public void ApplyToAllHoldsForTheRestOfTheBatch()
    {
        using var dir = new TempDir();
        var source = dir.WriteText("same.txt", "new");
        var a = Compress(dir, "a.zip", source);
        var b = Compress(dir, "b.zip", source);
        dir.WriteText("out\\same.txt", "old");
        var interaction = new CountingOverwrite(new(OverwriteChoice.Skip, ApplyToAll: true));

        BatchExtract.Run([a, b], new(dir["out"], FolderMode.Never, OverwriteMode.Ask), interaction);

        Assert.Equal(1, interaction.Questions);
        Assert.Equal("old", File.ReadAllText(dir["out\\same.txt"]));
    }

    [Fact]
    public void CancellingStopsTheWholeBatch()
    {
        using var dir = new TempDir();
        var source = dir.WriteText("in.txt", "new");
        var a = Compress(dir, "a.zip", source);
        var b = Compress(dir, "b.zip", source);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => BatchExtract.Run([a, b], Each(dir["out"]), ct: cts.Token));
        Assert.False(Directory.Exists(dir["out"]));

        // "Cancel" in the overwrite question means stop as well.
        dir.WriteText("out2\\in.txt", "old");
        Assert.ThrowsAny<OperationCanceledException>(() => BatchExtract.Run(
            [a, b], new(dir["out2"], FolderMode.Never, OverwriteMode.Ask), new CountingOverwrite(new(OverwriteChoice.Cancel))));
    }

    // ───────────────────────── strings ─────────────────────────

    private static Dictionary<string, string> Strings(string culture)
    {
        var resources = new ResourceManager("DdoddoZip.App.Resources.Strings", typeof(LocalizationManager).Assembly);
        var info = culture == "ko" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(culture); // ko is the neutral set
        var set = resources.GetResourceSet(info, createIfNotExists: true, tryParents: false)!;
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("zh-Hans")]
    [InlineData("es")]
    [InlineData("ja")]
    public void EveryLanguageHasTheSameKeysAndPlaceholdersAsKorean(string culture)
    {
        var korean = Strings("ko");
        var other = Strings(culture);

        Assert.Equal(korean.Keys.Order(StringComparer.Ordinal), other.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, value) in korean)
        {
            static IEnumerable<string> Holes(string s) => Regex.Matches(s, @"\{\d").Select(m => m.Value).Distinct().Order();
            Assert.True(Holes(value).SequenceEqual(Holes(other[key])), $"{culture}: placeholders differ in '{key}'");
        }
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    public void SearchAndBatchStringsExist(string culture)
    {
        var strings = Strings(culture);
        foreach (var key in new[]
        {
            "Main_Search", "Main_SearchHint", "Main_SearchTip", "Main_SearchCloseTip", "Main_SearchCount", "Main_SearchNone",
            "Main_ColLocation", "Ext_BatchTitle", "Ext_EachFolder", "Ext_BatchSummary", "Batch_Extracting", "Batch_ResultTitle",
            "Batch_Summary", "Batch_AllDone", "Batch_SomeFailed", "Batch_NoPassword", "Batch_More",
        })
        {
            Assert.True(strings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value), $"{culture}: {key}");
        }
    }
}
