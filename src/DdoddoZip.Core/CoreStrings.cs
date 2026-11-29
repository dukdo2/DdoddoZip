using System.Globalization;
using System.Resources;

namespace DdoddoZip.Core;

/// <summary>F21: translated strings for Core's user-facing messages (mostly exception text).
/// Resolves through CultureInfo.CurrentUICulture, which the app sets at startup; the neutral
/// resource is Korean. A host that does not set the UI culture (e.g. the CLI) gets the OS culture.</summary>
public static class CoreStrings
{
    private static readonly ResourceManager Rm =
        new("DdoddoZip.Core.Resources.CoreStrings", typeof(CoreStrings).Assembly);

    /// <summary>Translated string for a key (falls back to the key when missing).</summary>
    public static string S(string key) => Rm.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    /// <summary>Formatted lookup with {0}, {1} placeholders.</summary>
    public static string S(string key, params object?[] args) => string.Format(S(key), args);
}
