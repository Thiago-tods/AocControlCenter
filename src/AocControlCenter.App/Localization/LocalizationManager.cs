using System.Globalization;
using System.Resources;
using AocControlCenter.App.Mvvm;
using AocControlCenter.Core.Preferences;

namespace AocControlCenter.App.Localization;

/// <summary>Looks up localized strings and switches language at runtime.</summary>
public interface ILocalizer
{
    /// <summary>The string for <paramref name="key"/> in the current language.</summary>
    string this[string key] { get; }

    /// <summary>Formats a string with arguments using the current culture.</summary>
    string Format(string key, params object?[] args);

    /// <summary>The active culture.</summary>
    CultureInfo Culture { get; }

    /// <summary>Raised after the language changed.</summary>
    event EventHandler? CultureChanged;

    /// <summary>Switches language. Accepts the codes in <see cref="AppLanguages"/>.</summary>
    void SetLanguage(string code);
}

/// <summary>
/// Resource-based localizer (<c>Resources/Strings.resx</c> and <c>Strings.pt-BR.resx</c>). XAML binds to the
/// indexer through <see cref="LocExtension"/>, so a language change updates every label without code in views.
/// </summary>
public sealed class LocalizationManager : ObservableObject, ILocalizer
{
    private static readonly ResourceManager Resources =
        new("AocControlCenter.App.Resources.Strings", typeof(LocalizationManager).Assembly);

    private CultureInfo _culture = CultureInfo.GetCultureInfo("en");

    /// <summary>The instance XAML markup extensions bind to. Set once at startup.</summary>
    public static LocalizationManager Instance { get; set; } = new();

    /// <summary>Keys that were requested but missing, for diagnostics and tests.</summary>
    public static HashSet<string> MissingKeys { get; } = [];

    /// <inheritdoc />
    public event EventHandler? CultureChanged;

    /// <inheritdoc />
    public CultureInfo Culture => _culture;

    /// <inheritdoc />
    public string this[string key]
    {
        get
        {
            var value = Resources.GetString(key, _culture);
            if (value is not null) return value;
            lock (MissingKeys) MissingKeys.Add(key);
            return $"[{key}]";
        }
    }

    /// <inheritdoc />
    public string Format(string key, params object?[] args) => string.Format(_culture, this[key], args);

    /// <inheritdoc />
    public void SetLanguage(string code)
    {
        var culture = Resolve(code);
        if (Equals(culture, _culture)) return;
        _culture = culture;
        OnPropertyChanged("Item[]");
        OnPropertyChanged(nameof(Culture));
        CultureChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Maps a language setting to a supported culture.</summary>
    public static CultureInfo Resolve(string code) => code switch
    {
        AppLanguages.English => CultureInfo.GetCultureInfo("en"),
        AppLanguages.PortugueseBrazil => CultureInfo.GetCultureInfo("pt-BR"),
        _ => CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "pt"
            ? CultureInfo.GetCultureInfo("pt-BR")
            : CultureInfo.GetCultureInfo("en"),
    };
}
