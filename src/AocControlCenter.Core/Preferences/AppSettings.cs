namespace AocControlCenter.Core.Preferences;

/// <summary>Language codes the application supports.</summary>
public static class AppLanguages
{
    /// <summary>Follow the Windows display language.</summary>
    public const string System = "system";
    /// <summary>English.</summary>
    public const string English = "en";
    /// <summary>Brazilian Portuguese.</summary>
    public const string PortugueseBrazil = "pt-BR";
}

/// <summary>Theme codes the application supports.</summary>
public static class AppThemes
{
    /// <summary>Dark charcoal theme (default).</summary>
    public const string Dark = "dark";
    /// <summary>Light theme.</summary>
    public const string Light = "light";
    /// <summary>Follow the Windows app mode.</summary>
    public const string System = "system";
}

/// <summary>User preferences persisted between runs.</summary>
public sealed record AppSettings
{
    /// <summary>One of <see cref="AppLanguages"/>.</summary>
    public string Language { get; init; } = AppLanguages.System;
    /// <summary>One of <see cref="AppThemes"/>.</summary>
    public string Theme { get; init; } = AppThemes.Dark;
    /// <summary>Whether the app starts with Windows. Off by default.</summary>
    public bool StartWithWindows { get; init; }
    /// <summary>Whether profiles may change Windows display modes. Off until display-change testing is authorized.</summary>
    public bool AllowProfileDisplayChanges { get; init; }
}

/// <summary>Persists <see cref="AppSettings"/>.</summary>
public interface IAppSettingsStore
{
    /// <summary>Loads settings. Returns defaults when no file exists; throws when the file is unreadable or corrupt.</summary>
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves settings atomically.</summary>
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}
