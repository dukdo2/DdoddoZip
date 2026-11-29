using System.Windows.Data;
using System.Windows.Markup;

namespace DdoddoZip.App.Services;

/// <summary>F21 markup extension: {loc:Str Key} resolves to the translated string for Key and
/// updates live when the language changes. It returns a one-way binding to
/// LocalizationManager.Instance[Key], so a culture change (PropertyChanged "Item[]") refreshes it.
/// The "Extension" suffix lets XAML write it as {loc:Str Key}.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class StrExtension : MarkupExtension
{
    public StrExtension() { }
    public StrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
