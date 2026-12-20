using System.Collections;
using System.Globalization;
using System.Resources;
using DdoddoZip.App.Services;
using DdoddoZip.Core;

namespace DdoddoZip.Tests;

/// <summary>v1.4.0: split archive guidance, remaining-time estimate, new strings in all languages.</summary>
public class Release140Tests
{
    private static void Touch(TempDir dir, params string[] names)
    {
        foreach (var n in names) dir.WriteText(n, "x");
    }

    // ---- split archives -------------------------------------------------------------

    [Fact]
    public void PlainZipAndUnrelatedFilesAreNotSplitSets()
    {
        using var dir = new TempDir();
        Touch(dir, "a.zip", "b.txt", "c.7z");
        Assert.Null(SplitArchiveSet.Inspect(dir["a.zip"]));
        Assert.Null(SplitArchiveSet.Inspect(dir["b.txt"]));
        Assert.Null(SplitArchiveSet.Inspect(dir["c.7z"]));
    }

    [Fact]
    public void NumberedSetPointsAtFirstPieceAndNamesMissingNumbers()
    {
        using var dir = new TempDir();
        Touch(dir, "data.7z.001", "data.7z.002", "data.7z.004", "data.7z.006");

        var info = SplitArchiveSet.Inspect(dir["data.7z.004"]);

        Assert.NotNull(info);
        Assert.Equal(SplitArchiveKind.Numbered, info!.Kind);
        Assert.Equal(dir["data.7z.001"], info.FirstPartPath);
        Assert.Equal(6, info.PartCount);
        Assert.Equal([3, 5], info.MissingNumbers);
        Assert.Equal(["data.7z.003", "data.7z.005"], info.MissingFiles);
        Assert.False(info.IsComplete);

        var message = SplitArchiveSet.Describe(info);
        Assert.NotNull(message);
        Assert.Contains("data.7z.003", message);
        Assert.Contains("data.7z.005", message);
        Assert.Contains("data.7z.001", message);
    }

    [Fact]
    public void LoneLaterPieceReportsEarlierOnesMissing()
    {
        using var dir = new TempDir();
        Touch(dir, "x.003");

        var info = SplitArchiveSet.Inspect(dir["x.003"])!;

        Assert.Equal([1, 2], info.MissingNumbers);
        Assert.Equal(dir["x.001"], info.FirstPartPath);
    }

    [Fact]
    public void CompleteNumberedSetOnlyAsksForFirstPieceWhenAnotherIsOpened()
    {
        using var dir = new TempDir();
        Touch(dir, "a.001", "a.002", "a.003");

        var first = SplitArchiveSet.Inspect(dir["a.001"])!;
        Assert.True(first.IsComplete);
        Assert.True(first.OpenedIsFirstPart);
        Assert.Null(SplitArchiveSet.Describe(first)); // nothing to say: open as usual

        var second = SplitArchiveSet.Inspect(dir["a.002"])!;
        Assert.True(second.IsComplete);
        Assert.False(second.OpenedIsFirstPart);
        var message = SplitArchiveSet.Describe(second);
        Assert.NotNull(message);
        Assert.Contains("a.001", message);
    }

    [Fact]
    public void ZipVolumesUseTheZipAsTheFirstPieceToOpen()
    {
        using var dir = new TempDir();
        Touch(dir, "set.z01", "set.z02", "set.zip");

        var fromZip = SplitArchiveSet.Inspect(dir["set.zip"])!;
        Assert.Equal(SplitArchiveKind.ZipVolumes, fromZip.Kind);
        Assert.True(fromZip.IsComplete);
        Assert.True(fromZip.OpenedIsFirstPart);
        Assert.Equal(3, fromZip.PartCount);

        var fromVolume = SplitArchiveSet.Inspect(dir["set.z02"])!;
        Assert.False(fromVolume.OpenedIsFirstPart);
        Assert.Contains("set.zip", SplitArchiveSet.Describe(fromVolume));
    }

    [Fact]
    public void ZipVolumesMissingTheFinalZipOrAVolumeAreReported()
    {
        using var dir = new TempDir();
        Touch(dir, "s.z01", "s.z03");

        var info = SplitArchiveSet.Inspect(dir["s.z03"])!;

        Assert.Equal([2, 4], info.MissingNumbers);
        Assert.Equal(["s.z02", "s.zip"], info.MissingFiles);
    }

    [Fact]
    public void RarPartsAreGroupedByTheirFirstPiece()
    {
        using var dir = new TempDir();
        Touch(dir, "v.part1.rar", "v.part3.rar");

        var info = SplitArchiveSet.Inspect(dir["v.part3.rar"])!;

        Assert.Equal(SplitArchiveKind.RarParts, info.Kind);
        Assert.Equal(dir["v.part1.rar"], info.FirstPartPath);
        Assert.Equal([2], info.MissingNumbers);
        Assert.Equal(["v.part2.rar"], info.MissingFiles);
    }

    [Fact]
    public void RarPartsKeepTheSetsZeroPadding()
    {
        using var dir = new TempDir();
        Touch(dir, "v.part01.rar", "v.part03.rar");

        var info = SplitArchiveSet.Inspect(dir["v.part03.rar"])!;

        Assert.Equal(["v.part02.rar"], info.MissingFiles);
        Assert.Equal(dir["v.part01.rar"], info.FirstPartPath);
    }

    [Fact]
    public void OpeningAPieceWithMissingSiblingsFailsWithAGuidingMessage()
    {
        using var dir = new TempDir();
        Touch(dir, "m.001", "m.003");

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(dir["m.003"]));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains("m.002", ex.Message);
    }

    [Fact]
    public void OpeningACompleteSetsLaterPieceTellsWhichFileToOpen()
    {
        using var dir = new TempDir();
        Touch(dir, "q.001", "q.002");

        var ex = Assert.Throws<ArchiveException>(() => ArchiveSession.Open(dir["q.002"]));

        Assert.Equal(ArchiveErrorKind.SplitArchive, ex.Kind);
        Assert.Contains("q.001", ex.Message);
    }

    // ---- remaining time -------------------------------------------------------------

    [Fact]
    public void EtaIsUnknownAtZeroPercentAndWithNoTotal()
    {
        var eta = new EtaEstimator();
        Assert.Null(eta.Update(0, 0, 1000));
        Assert.Null(eta.Update(1, 0, 1000));
        Assert.Null(eta.BytesPerSecond);

        var none = new EtaEstimator();
        Assert.Null(none.Update(0, 0, 0));
        Assert.Null(none.Update(2, 500, 0));
    }

    [Fact]
    public void EtaFollowsSteadyProgress()
    {
        var eta = new EtaEstimator();
        eta.Update(0, 0, 1000);
        var left = eta.Update(2, 200, 1000); // 100 B/s, 800 B to go

        Assert.NotNull(left);
        Assert.Equal(8, left!.Value.TotalSeconds, 3);
        Assert.Equal(100, eta.BytesPerSecond!.Value, 3);
    }

    [Fact]
    public void EtaIsAnAverageOverTheWindowNotTheLastBlip()
    {
        var eta = new EtaEstimator(windowSeconds: 10);
        eta.Update(0, 0, 10_000);
        eta.Update(5, 500, 10_000);
        var left = eta.Update(6, 5_500, 10_000); // a burst in the last second

        // average over 6 s: 5500 B / 6 s, not the 5000 B/s of the last second
        Assert.Equal(5500.0 / 6, eta.BytesPerSecond!.Value, 3);
        Assert.Equal(4500 / (5500.0 / 6), left!.Value.TotalSeconds, 3);
    }

    [Fact]
    public void EtaIsZeroWhenDoneAndSmallJustBeforeTheEnd()
    {
        var eta = new EtaEstimator();
        eta.Update(0, 0, 1000);
        var near = eta.Update(9, 990, 1000);
        Assert.NotNull(near);
        Assert.True(near!.Value < TimeSpan.FromSeconds(1.5));

        Assert.Equal(TimeSpan.Zero, eta.Update(10, 1000, 1000));
        Assert.Equal(TimeSpan.Zero, eta.Update(11, 1200, 1000)); // never negative
    }

    [Fact]
    public void EtaIsUnknownWhenProgressStalls()
    {
        var eta = new EtaEstimator(windowSeconds: 5);
        eta.Update(0, 100, 1000);
        Assert.Null(eta.Update(1, 100, 1000));
        Assert.Null(eta.Update(3, 100, 1000));
        Assert.Null(eta.Update(20, 100, 1000)); // the window has moved on, still no bytes
        Assert.Null(eta.BytesPerSecond);
    }

    [Fact]
    public void EtaIgnoresTooShortASpanAndRestartsWhenTheCounterGoesBack()
    {
        var eta = new EtaEstimator();
        eta.Update(0, 0, 1000);
        Assert.Null(eta.Update(0.1, 50, 1000)); // under half a second: not trusted

        eta.Update(5, 800, 1000);
        // a new phase starts over from zero
        Assert.Null(eta.Update(6, 0, 1000));
        Assert.NotNull(eta.Update(8, 200, 1000));
    }

    // ---- strings --------------------------------------------------------------------

    [Fact]
    public void NewAppStringsExistInEveryLanguage()
    {
        var rm = new ResourceManager("DdoddoZip.App.Resources.Strings", typeof(LocalizationManager).Assembly);
        string[] keys = ["Pwd_WrongAttempt", "Prog_Speed", "Prog_EtaLeft", "Prog_EtaCalculating"];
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
            Assert.Contains("{0}", entries["Prog_EtaLeft"]);
            Assert.Contains("{0}", entries["Pwd_WrongAttempt"]);
        }
    }

    [Fact]
    public void SplitMessagesExistInEveryCoreLanguage()
    {
        var rm = new ResourceManager("DdoddoZip.Core.Resources.CoreStrings", typeof(CoreStrings).Assembly);
        foreach (var culture in new[] { "", "en", "ja", "zh-Hans", "es" })
        {
            var set = rm.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false);
            Assert.NotNull(set);
            var entries = set!.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => e.Value as string);
            foreach (var key in new[] { "Core_SplitMissing", "Core_SplitNotFirst" })
            {
                Assert.True(entries.TryGetValue(key, out var v), $"'{culture}' is missing {key}");
                Assert.False(string.IsNullOrWhiteSpace(v));
            }
            Assert.Contains("{2}", entries["Core_SplitMissing"]);
            Assert.Contains("{1}", entries["Core_SplitNotFirst"]);
        }
    }
}
