using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace DdoddoZip.App.Services;

/// <summary>F21 localization. Holds the current UI culture and serves translated strings from the
/// embedded .resx set (Resources/Strings[.lang].resx). The {loc:Str Key} markup binds to this
/// singleton's indexer, so changing the language raises PropertyChanged and every bound text
/// updates live - no restart. The neutral resource is Korean (see csproj NeutralResourcesLanguage).</summary>
public sealed class LocalizationManager : INotifyPropertyChanged
{
    public static LocalizationManager Instance { get; } = new();

    /// <summary>Supported UI cultures in menu order (ko is the neutral/base resource).</summary>
    public static readonly string[] Supported = { "ko", "en", "zh-Hans", "es", "ja" };

    private readonly ResourceManager _rm =
        new("DdoddoZip.App.Resources.Strings", typeof(LocalizationManager).Assembly);

    private LocalizationManager() { }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Current UI culture actually in use (one of <see cref="Supported"/>).</summary>
    public CultureInfo Current { get; private set; } = CultureInfo.CurrentUICulture;

    /// <summary>Indexer used by the {loc:Str} binding. Falls back to the key when missing.</summary>
    public string this[string key] => _rm.GetString(key, Current) ?? key;

    /// <summary>Convenience lookup for code-behind (uses the current culture).</summary>
    public string Get(string key) => this[key];

    /// <summary>Short code-behind accessor: LocalizationManager.S("Key").</summary>
    public static string S(string key) => Instance[key];

    /// <summary>Formatted lookup: LocalizationManager.S("Key", arg0, ...) with {0}, {1} placeholders.</summary>
    public static string S(string key, params object?[] args) =>
        string.Format(Instance[key], args);

    public void SetCulture(CultureInfo culture)
    {
        Current = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        // "Item[]" tells WPF every indexer binding ({loc:Str}) is stale.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public void ApplyFromSettings() => SetCulture(Resolve(AppSettings.Current.Language));

    /// <summary>Resolve an AppSettings.Language value ("auto"/"ko"/"en"/...) to one of the five
    /// supported cultures. "auto" follows the Windows display language, falling back to English.</summary>
    public static CultureInfo Resolve(string? language)
    {
        string code = string.IsNullOrEmpty(language) || language == "auto"
            ? MatchSystem()
            : (Array.IndexOf(Supported, language) >= 0 ? language! : "en");
        return CultureInfo.GetCultureInfo(code);
    }

    private static string MatchSystem()
    {
        var ui = CultureInfo.CurrentUICulture; // Windows display language at startup
        if (Array.IndexOf(Supported, ui.Name) >= 0) return ui.Name;      // exact (e.g. zh-Hans)
        if (ui.TwoLetterISOLanguageName == "zh") return "zh-Hans";        // any Chinese -> Simplified
        if (Array.IndexOf(Supported, ui.TwoLetterISOLanguageName) >= 0)  // ko/en/es/ja
            return ui.TwoLetterISOLanguageName;
        return "en";
    }
}
