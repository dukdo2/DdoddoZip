using System.Collections;
using System.Globalization;
using System.Resources;
using DdoddoZip.App.Services;

namespace DdoddoZip.Tests;

public class LocalizationTests
{
    private static readonly ResourceManager Strings = new(
        "DdoddoZip.App.Resources.Strings",
        typeof(LocalizationManager).Assembly);

    [Fact]
    public void EnglishResourceContainsEveryNonEmptyNeutralString()
    {
        var neutral = Strings.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false);
        var english = Strings.GetResourceSet(CultureInfo.GetCultureInfo("en"), createIfNotExists: true, tryParents: false);

        Assert.NotNull(neutral);
        Assert.NotNull(english);

        var englishEntries = english!.Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => entry.Value as string);

        foreach (DictionaryEntry entry in neutral!)
        {
            string key = Assert.IsType<string>(entry.Key);
            Assert.True(englishEntries.TryGetValue(key, out var value), $"English resource is missing '{key}'.");
            Assert.False(string.IsNullOrWhiteSpace(value), $"English resource '{key}' is empty.");
        }
    }

    [Fact]
    public void EnUsLoadsEnglishAndChangingCultureRaisesIndexerNotification()
    {
        var localization = LocalizationManager.Instance;
        CultureInfo original = localization.Current;
        var notifications = new List<string?>();
        localization.PropertyChanged += OnPropertyChanged;

        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo("en-US"));

            Assert.Equal("en-US", localization.Current.Name);
            Assert.Equal("Settings", localization["Settings_Title"]);
            Assert.Contains("Item[]", notifications);

            notifications.Clear();
            localization.SetCulture(CultureInfo.GetCultureInfo("ko"));
            Assert.Equal("설정", localization["Settings_Title"]);
            Assert.Contains("Item[]", notifications);
        }
        finally
        {
            localization.SetCulture(original);
            localization.PropertyChanged -= OnPropertyChanged;
        }

        void OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
            notifications.Add(e.PropertyName);
    }
}
