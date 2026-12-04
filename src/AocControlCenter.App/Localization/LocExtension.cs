using System.Windows.Data;
using System.Windows.Markup;

namespace AocControlCenter.App.Localization;

/// <summary>XAML markup extension: <c>Text="{loc:Loc Nav.Dashboard}"</c>. Re-evaluates when the language changes.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    /// <summary>Creates the extension.</summary>
    public LocExtension() { }

    /// <summary>Creates the extension for a key.</summary>
    public LocExtension(string key) => Key = key;

    /// <summary>Resource key.</summary>
    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    /// <inheritdoc />
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
        }.ProvideValue(serviceProvider);
}
