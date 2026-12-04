using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using AocControlCenter.Core.Preferences;
using Microsoft.Win32;

namespace AocControlCenter.App.Services;

/// <summary>Applies the color theme.</summary>
public interface IThemeService
{
    /// <summary>Applies one of <see cref="AppThemes"/>.</summary>
    void Apply(string theme);

    /// <summary>Makes a window follow the theme (title bar color).</summary>
    void AttachWindow(Window window);
}

/// <summary>Reads and writes the "start with Windows" registration for the current user.</summary>
public interface IStartupRegistration
{
    /// <summary>True when the app is registered to start with Windows.</summary>
    bool IsEnabled();

    /// <summary>Registers or unregisters the app. Only called when the user changes the setting.</summary>
    void SetEnabled(bool enabled);
}

/// <summary>Application version details for the Settings page.</summary>
public interface IAppInfo
{
    /// <summary>Application version.</summary>
    string Version { get; }
    /// <summary>.NET runtime description.</summary>
    string Runtime { get; }
    /// <summary>Operating system description.</summary>
    string OperatingSystem { get; }
}

/// <inheritdoc />
public sealed class AppInfo : IAppInfo
{
    /// <inheritdoc />
    public string Version { get; } =
        (typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? typeof(AppInfo).Assembly.GetName().Version?.ToString() ?? "0.0.0").Split('+')[0];

    /// <inheritdoc />
    public string Runtime { get; } = RuntimeInformation.FrameworkDescription;

    /// <inheritdoc />
    public string OperatingSystem { get; } = RuntimeInformation.OSDescription;
}

/// <summary>Theme switching by replacing the color dictionary in the application resources.</summary>
public sealed class ThemeService : IThemeService
{
    private static readonly Uri DarkUri = new("pack://application:,,,/AocControlCenter;component/Themes/Colors.Dark.xaml");
    private static readonly Uri LightUri = new("pack://application:,,,/AocControlCenter;component/Themes/Colors.Light.xaml");
    private bool _dark = true;

    /// <inheritdoc />
    public void Apply(string theme)
    {
        _dark = theme switch
        {
            AppThemes.Light => false,
            AppThemes.System => !SystemUsesLightApps(),
            _ => true,
        };

        var resources = Application.Current?.Resources;
        if (resources is null) return;
        var existing = resources.MergedDictionaries.FirstOrDefault(d =>
            d.Source is { } s && s.OriginalString.Contains("Colors.", StringComparison.Ordinal));
        var replacement = new ResourceDictionary { Source = _dark ? DarkUri : LightUri };
        if (existing is null) resources.MergedDictionaries.Insert(0, replacement);
        else resources.MergedDictionaries[resources.MergedDictionaries.IndexOf(existing)] = replacement;

        foreach (Window w in Application.Current!.Windows) DarkTitleBar.Apply(w, _dark);
    }

    /// <inheritdoc />
    public void AttachWindow(Window window) => DarkTitleBar.Apply(window, _dark);

    private static bool SystemUsesLightApps() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int v && v == 1;
}

/// <summary>Colors the window title bar to match the theme (cosmetic; no hardware involved).</summary>
internal static class DarkTitleBar
{
    private const int UseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window, bool dark)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        var value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref value, sizeof(int)); // best effort: older Windows ignores it
    }
}

/// <summary>HKCU Run-key registration.</summary>
public sealed class RegistryStartupRegistration : IStartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AocControlCenter";

    /// <inheritdoc />
    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    /// <inheritdoc />
    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey)
            ?? throw new InvalidOperationException("Cannot open the Windows startup registry key.");
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine the application path.");
            key.SetValue(ValueName, $"\"{exe}\"");
        }
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

/// <summary>Raises <see cref="Changed"/> when Windows reports a display configuration change.</summary>
public sealed class SystemEventsDisplayChangeNotifier : IDisplayChangeNotifier, IDisposable
{
    private EventHandler? _changed;

    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add
        {
            if (_changed is null) SystemEvents.DisplaySettingsChanged += OnChanged;
            _changed += value;
        }
        remove
        {
            _changed -= value;
            if (_changed is null) SystemEvents.DisplaySettingsChanged -= OnChanged;
        }
    }

    private void OnChanged(object? sender, EventArgs e) => _changed?.Invoke(this, e);

    /// <summary>Detaches from system events.</summary>
    public void Dispose() => SystemEvents.DisplaySettingsChanged -= OnChanged;
}

/// <summary>Holds the current <see cref="AppSettings"/> and applies changes (language, theme, startup) then persists them.</summary>
public interface ISettingsService
{
    /// <summary>Current settings.</summary>
    AppSettings Current { get; }

    /// <summary>Loads and applies the saved settings. Never touches monitor hardware.</summary>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Applies and saves new settings.</summary>
    Task UpdateAsync(AppSettings settings, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class SettingsService(
    IAppSettingsStore store, Localization.ILocalizer localizer, IThemeService theme,
    IStartupRegistration startup, OperationLog log) : ISettingsService
{
    /// <inheritdoc />
    public AppSettings Current { get; private set; } = new();

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try { Current = await store.LoadAsync(cancellationToken); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Current = new AppSettings();
            log.Add(OperationLevel.Warning, "Settings", "Settings could not be loaded; defaults are used.", ex.Message);
        }
        localizer.SetLanguage(Current.Language);
        theme.Apply(Current.Theme);
    }

    /// <inheritdoc />
    public async Task UpdateAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (settings.StartWithWindows != Current.StartWithWindows) startup.SetEnabled(settings.StartWithWindows);
        localizer.SetLanguage(settings.Language);
        theme.Apply(settings.Theme);
        Current = settings;
        await store.SaveAsync(settings, cancellationToken);
    }
}
